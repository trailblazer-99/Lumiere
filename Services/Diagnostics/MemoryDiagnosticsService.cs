using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Services.Diagnostics;

/// <summary>
/// Headless, 100% local, bounded-memory diagnostics and trend analytics service.
/// Tracks all 4 memory budgets (Managed GC, Process/Native/GUI handles, reported GPU cache estimates,
/// and strict descendant WebView2 child processes), logs compact JSONL to
/// <c>%APPDATA%\LumiereMediaPlayer\memory_profile.log</c> (&lt;= 2 MB rolling), and triggers
/// tiered real reclamation when <see cref="MemoryBudgetPolicy"/> detects sustained pressure.
/// </summary>
public sealed class MemoryDiagnosticsService : IDisposable
{
    public const long MaxMemoryLogBytes = 2L * 1024L * 1024L;
    public const int DefaultRingCapacity = 120;
    private const uint GR_GDIOBJECTS = 0;
    private const uint GR_USEROBJECTS = 1;
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const long AutoTrimReclaimThresholdBytes = 2L * 1024L * 1024L;
    private const int MaxAutoTrimBackoffExponent = 3;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private static readonly TimeSpan NormalInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ElevatedInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan NormalAutoTrimCooldown = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan DeepAutoTrimCooldown = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ChildProcessQueryMinInterval = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly record struct ProviderEntry(string Name, Func<MemorySubsystemStats> Callback);

    private readonly string _logDirectory;
    private readonly int _ringCapacity;
    private readonly MemoryBudgetThresholds _thresholds;
    private readonly object _sync = new();
    private readonly List<ProviderEntry> _providers = new();
    private readonly MemorySnapshot[] _ring;
    private int _ringHead;
    private int _ringCount;
    private long _peakPrivateBytes;
    private MemorySnapshot? _peakSnapshot;
    private DateTimeOffset _lastAutoTrimUtc = DateTimeOffset.MinValue;
    private int _normalTrimNoOpCount;
    private readonly object _childScanLock = new();
    private long _lastChildScanTickMs = long.MinValue;
    private (int Count, long PrivateBytes, long WorkingSetBytes) _lastChildStats;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _started;
    private int _paused;
    private int _captureInFlight;
    private int _disposed;
    private readonly bool _enableAutoTrim;
    private readonly bool _enableFileLogging;
    private readonly Func<bool, (int Count, long PrivateBytes, long WorkingSetBytes)> _childProcessSampler;

    public static string LogFileName => "memory_profile.log";
    public static string BackupLogFileName => "memory_profile.log.old";
    public static string DefaultLogDirectory => LumiereDiagnosticsLogger.LogDirectory;
    public static string LogFilePath => Path.Combine(DefaultLogDirectory, LogFileName);

    public MemoryDiagnosticsService(
        string? logDirectory = null,
        int ringCapacity = DefaultRingCapacity,
        MemoryBudgetThresholds? thresholds = null,
        bool enableAutoTrim = true,
        bool enableFileLogging = true,
        Func<bool, (int Count, long PrivateBytes, long WorkingSetBytes)>? childProcessSampler = null)
    {
        _logDirectory = string.IsNullOrWhiteSpace(logDirectory) ? DefaultLogDirectory : logDirectory;
        _ringCapacity = Math.Clamp(ringCapacity, 4, 512);
        _ring = new MemorySnapshot[_ringCapacity];
        _thresholds = thresholds ?? MemoryBudgetPolicy.Default;
        _enableAutoTrim = enableAutoTrim;
        _enableFileLogging = enableFileLogging;
        _childProcessSampler = childProcessSampler ?? SampleDescendantWebView2Processes;
    }

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            return;
        }

        MemoryTrimHelper.SetCompletedCallback(OnTrimCompleted);
        _loopCts = new CancellationTokenSource();
        CancellationToken ct = _loopCts.Token;

        // Initial post-first-frame snapshot off the UI thread.
        _ = Task.Run(() => CaptureSnapshot("Startup", includeChildProcesses: false), ct);
        _loopTask = Task.Run(() => RunSamplingLoopAsync(ct), ct);
    }

    public void SetMinimized(bool minimized)
    {
        int next = minimized ? 1 : 0;
        int prev = Interlocked.Exchange(ref _paused, next);
        if (prev == next)
        {
            return;
        }
        if (!minimized)
        {
            CaptureSnapshotAsync("Restored", includeChildProcesses: true);
        }
    }

    public IDisposable RegisterProvider(string name, Func<MemorySubsystemStats> callback)
    {
        if (string.IsNullOrWhiteSpace(name) || callback == null)
        {
            return NullDisposable.Instance;
        }

        var entry = new ProviderEntry(name, callback);
        lock (_sync)
        {
            _providers.Add(entry);
        }

        return new ProviderToken(this, entry);
    }

    public void CaptureSnapshotAsync(string reason, bool includeChildProcesses = false)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _captureInFlight, 1, 0) != 0)
        {
            return; // Coalesce rapid bursts so sampling never competes with UI/playback
        }

        _ = Task.Run(() =>
        {
            try
            {
                CaptureSnapshot(reason, includeChildProcesses);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
            finally
            {
                Interlocked.Exchange(ref _captureInFlight, 0);
            }
        });
    }

    public MemorySnapshot CaptureSnapshot(string reason, bool includeChildProcesses = false)
    {
        long privateBytes = 0, workingSetBytes = 0, peakWorkingSetBytes = 0, pagedBytes = 0;
        int threadCount = 0, handleCount = 0, userObjects = 0, gdiObjects = 0;

        try
        {
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            privateBytes = proc.PrivateMemorySize64;
            workingSetBytes = proc.WorkingSet64;
            peakWorkingSetBytes = proc.PeakWorkingSet64;
            pagedBytes = proc.PagedMemorySize64;
            handleCount = proc.HandleCount;
            threadCount = proc.Threads.Count;
            IntPtr h = proc.Handle;
            gdiObjects = (int)GetGuiResources(h, GR_GDIOBJECTS);
            userObjects = (int)GetGuiResources(h, GR_USEROBJECTS);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        var gcInfo = GC.GetGCMemoryInfo();
        long lohSize = 0, lohFragSize = 0, pohSize = 0;
        if (gcInfo.GenerationInfo.Length >= 4)
        {
            lohSize = gcInfo.GenerationInfo[3].SizeAfterBytes;
            lohFragSize = gcInfo.GenerationInfo[3].FragmentationAfterBytes;
        }
        if (gcInfo.GenerationInfo.Length >= 5)
        {
            pohSize = gcInfo.GenerationInfo[4].SizeAfterBytes;
        }

        var childStats = _childProcessSampler(includeChildProcesses);

        ProviderEntry[] providers;
        lock (_sync)
        {
            providers = _providers.Count > 0 ? _providers.ToArray() : Array.Empty<ProviderEntry>();
        }

        var subsystems = new List<MemorySubsystemStats>(providers.Length);
        long estimatedGpuBytes = 0;
        for (int i = 0; i < providers.Length; i++)
        {
            try
            {
                MemorySubsystemStats stat = providers[i].Callback();
                subsystems.Add(stat);
                if (stat.Name.StartsWith("Gpu:", StringComparison.OrdinalIgnoreCase) ||
                    stat.Name.StartsWith("Lumen", StringComparison.OrdinalIgnoreCase))
                {
                    estimatedGpuBytes += Math.Max(0L, stat.EstimatedBytes);
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        var snapshot = new MemorySnapshot(
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(reason) ? "Unknown" : reason,
            privateBytes,
            workingSetBytes,
            peakWorkingSetBytes,
            pagedBytes,
            threadCount,
            handleCount,
            userObjects,
            gdiObjects,
            GC.GetTotalMemory(forceFullCollection: false),
            gcInfo.TotalCommittedBytes,
            gcInfo.FragmentedBytes,
            gcInfo.TotalAvailableMemoryBytes,
            gcInfo.HighMemoryLoadThresholdBytes,
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            Math.Round(gcInfo.PauseTimePercentage, 3),
            lohSize,
            pohSize,
            childStats.Count,
            childStats.PrivateBytes,
            childStats.WorkingSetBytes,
            estimatedGpuBytes,
            subsystems,
            lohFragSize,
            gcInfo.MemoryLoadBytes);

        MemoryPolicyEvaluation eval;
        bool shouldTrim = false;
        lock (_sync)
        {
            _ring[_ringHead] = snapshot;
            _ringHead = (_ringHead + 1) % _ringCapacity;
            if (_ringCount < _ringCapacity)
            {
                _ringCount++;
            }

            if (privateBytes >= _peakPrivateBytes)
            {
                _peakPrivateBytes = privateBytes;
                _peakSnapshot = snapshot;
            }

            eval = MemoryBudgetPolicy.Evaluate(GetSamplesUnsafe(), _thresholds);
            TimeSpan effectiveNormalCooldown = TimeSpan.FromTicks(NormalAutoTrimCooldown.Ticks << _normalTrimNoOpCount);
            if (_enableAutoTrim &&
                !reason.StartsWith("Trim:", StringComparison.Ordinal) &&
                !string.Equals(reason, "Shutdown", StringComparison.Ordinal) &&
                MemoryBudgetPolicy.ShouldAutoTrim(eval, snapshot.TimestampUtc, _lastAutoTrimUtc, effectiveNormalCooldown, DeepAutoTrimCooldown))
            {
                _lastAutoTrimUtc = snapshot.TimestampUtc;
                shouldTrim = true;
            }
        }

        if (_enableFileLogging)
        {
            WriteLogLine(snapshot, eval);
        }

        if (shouldTrim)
        {
            MemoryTrimHelper.TrimAsync(eval.RecommendedTrim, delayMs: 100);
        }

        return snapshot;
    }

    public object BuildReportObject()
    {
        MemorySnapshot[] samples;
        long peakPrivate;
        MemorySnapshot? peakSnap;
        lock (_sync)
        {
            samples = GetSamplesUnsafe();
            peakPrivate = _peakPrivateBytes;
            peakSnap = _peakSnapshot;
        }

        MemoryTrendReport trend = MemoryBudgetPolicy.BuildTrendReport(samples, peakPrivate, _thresholds);
        MemorySnapshot? latest = samples.Length > 0 ? samples[^1] : null;

        return new
        {
            GeneratedUtc = DateTimeOffset.UtcNow,
            Thresholds = new
            {
                ElevatedPrivateMb = Math.Round(_thresholds.ElevatedPrivateBytes / (1024.0 * 1024.0), 1),
                CriticalPrivateMb = Math.Round(_thresholds.CriticalPrivateBytes / (1024.0 * 1024.0), 1),
                ElevatedManagedMb = Math.Round(_thresholds.ElevatedManagedHeapBytes / (1024.0 * 1024.0), 1),
                ElevatedGpuEstimateMb = Math.Round(_thresholds.ElevatedGpuEstimateBytes / (1024.0 * 1024.0), 1),
                LeakSlopeMbPerMin = _thresholds.LeakSlopeMbPerMin
            },
            Trend = new
            {
                trend.SampleCount,
                trend.WindowMinutes,
                StartPrivateMb = Math.Round(trend.StartPrivateBytes / (1024.0 * 1024.0), 2),
                CurrentPrivateMb = Math.Round(trend.CurrentPrivateBytes / (1024.0 * 1024.0), 2),
                PeakPrivateMb = Math.Round(trend.PeakPrivateBytes / (1024.0 * 1024.0), 2),
                trend.PrivateSlopeMbPerMin,
                trend.ManagedSlopeMbPerMin,
                EstimatedGpuMb = Math.Round(trend.EstimatedGpuBytes / (1024.0 * 1024.0), 2),
                WebView2PrivateMb = Math.Round(trend.WebView2PrivateBytes / (1024.0 * 1024.0), 2),
                trend.WebView2ProcessCount,
                AlertLevel = trend.AlertLevel.ToString(),
                trend.Reason
            },
            Latest = latest == null ? null : ToRedactedDto(latest),
            Peak = peakSnap == null ? null : ToRedactedDto(peakSnap),
            TopSubsystems = trend.TopSubsystems.Select(static s => new
            {
                s.Name,
                EstimatedMb = Math.Round(s.EstimatedBytes / (1024.0 * 1024.0), 3),
                s.EstimatedBytes,
                s.ItemCount,
                s.Detail
            }).ToArray(),
            RecentMilestones = samples.Skip(Math.Max(0, samples.Length - 20)).Select(static s => new
            {
                s.TimestampUtc,
                s.Reason,
                PrivateMb = Math.Round(s.PrivateMb, 2),
                ManagedMb = Math.Round(s.ManagedHeapMb, 2),
                GpuEstMb = Math.Round(s.EstimatedGpuMb, 2),
                Wv2Mb = Math.Round(s.WebView2PrivateMb, 2),
                s.WebView2ProcessCount,
                s.HandleCount
            }).ToArray()
        };
    }

    public MemoryTrendReport GetTrendReport()
    {
        lock (_sync)
        {
            return MemoryBudgetPolicy.BuildTrendReport(GetSamplesUnsafe(), _peakPrivateBytes, _thresholds);
        }
    }

    public async Task ShutdownAsync(TimeSpan timeout)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        MemoryTrimHelper.SetCompletedCallback(null);

        try
        {
            CaptureSnapshot("Shutdown", includeChildProcesses: false);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        CancellationTokenSource? cts = Interlocked.Exchange(ref _loopCts, null);
        if (cts != null)
        {
            try { cts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            cts.Dispose();
        }

        Task? loop = _loopTask;
        if (loop != null)
        {
            try
            {
                await loop.WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    public void Dispose()
    {
        _ = ShutdownAsync(TimeSpan.FromMilliseconds(200));
    }

    private async Task RunSamplingLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                MemoryAlertLevel level = GetTrendReport().AlertLevel;
                TimeSpan delay = level is MemoryAlertLevel.Elevated or MemoryAlertLevel.LeakSuspect or MemoryAlertLevel.Critical
                    ? ElevatedInterval
                    : NormalInterval;

                await Task.Delay(delay, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (Volatile.Read(ref _paused) != 0)
                {
                    continue;
                }

                CaptureSnapshot("Periodic", includeChildProcesses: true);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void OnTrimCompleted(MemoryTrimTier tier, long beforeManaged, long afterManaged, double elapsedMs)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        double deltaMb = (afterManaged - beforeManaged) / (1024.0 * 1024.0);
        if (tier == MemoryTrimTier.Normal)
        {
            long reclaimed = beforeManaged - afterManaged;
            lock (_sync)
            {
                _normalTrimNoOpCount = reclaimed < AutoTrimReclaimThresholdBytes
                    ? Math.Min(MaxAutoTrimBackoffExponent, _normalTrimNoOpCount + 1)
                    : 0;
            }
        }
        else if (tier == MemoryTrimTier.Deep)
        {
            lock (_sync) { _normalTrimNoOpCount = 0; }
        }
        if (_enableFileLogging)
        {
            string line = JsonSerializer.Serialize(new
            {
                ts = DateTimeOffset.UtcNow,
                ev = $"Trim:{tier}",
                managedBeforeMb = Math.Round(beforeManaged / (1024.0 * 1024.0), 2),
                managedAfterMb = Math.Round(afterManaged / (1024.0 * 1024.0), 2),
                managedDeltaMb = Math.Round(deltaMb, 2),
                elapsedMs = Math.Round(elapsedMs, 1)
            }, CompactJson);
            RollingFileLogger.Enqueue(_logDirectory, LogFileName, BackupLogFileName, line + "\n", MaxMemoryLogBytes);
        }

        if (tier >= MemoryTrimTier.Normal)
        {
            CaptureSnapshotAsync($"Trim:{tier}", includeChildProcesses: false);
        }
    }

    private void WriteLogLine(MemorySnapshot s, MemoryPolicyEvaluation eval)
    {
        try
        {
            string line = JsonSerializer.Serialize(new
            {
                ts = s.TimestampUtc,
                ev = s.Reason,
                alert = eval.AlertLevel.ToString(),
                privMb = Math.Round(s.PrivateMb, 2),
                wsMb = Math.Round(s.WorkingSetMb, 2),
                mgdMb = Math.Round(s.ManagedHeapMb, 2),
                lohMb = Math.Round(s.LohSizeBytes / (1024.0 * 1024.0), 2),
                lohFragMb = Math.Round(s.LohFragmentedMb, 2),
                memLoadMb = Math.Round(s.MemoryLoadMb, 1),
                gpuEstMb = Math.Round(s.EstimatedGpuMb, 2),
                wv2Cnt = s.WebView2ProcessCount,
                wv2PrivMb = Math.Round(s.WebView2PrivateMb, 2),
                hnd = s.HandleCount,
                thr = s.ThreadCount,
                gdi = s.GdiObjects,
                usr = s.UserObjects,
                g0 = s.Gen0Collections,
                g1 = s.Gen1Collections,
                g2 = s.Gen2Collections,
                gcPausePct = s.PauseTimePercentage,
                slopeMbMin = Math.Round(eval.PrivateSlopeMbPerMin, 3)
            }, CompactJson);

            RollingFileLogger.Enqueue(_logDirectory, LogFileName, BackupLogFileName, line + "\n", MaxMemoryLogBytes);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private MemorySnapshot[] GetSamplesUnsafe()
    {
        if (_ringCount == 0)
        {
            return Array.Empty<MemorySnapshot>();
        }

        var result = new MemorySnapshot[_ringCount];
        int start = (_ringHead - _ringCount + _ringCapacity) % _ringCapacity;
        for (int i = 0; i < _ringCount; i++)
        {
            result[i] = _ring[(start + i) % _ringCapacity];
        }
        return result;
    }

    private (int Count, long PrivateBytes, long WorkingSetBytes) SampleDescendantWebView2Processes(bool includeChildProcesses)
    {
        if (!includeChildProcesses)
        {
            lock (_childScanLock)
            {
                return _lastChildStats;
            }
        }

        lock (_childScanLock)
        {
            long now = Environment.TickCount64;
            if (_lastChildScanTickMs != long.MinValue && (now - _lastChildScanTickMs) < (long)ChildProcessQueryMinInterval.TotalMilliseconds)
            {
                return _lastChildStats;
            }
            _lastChildScanTickMs = now;

            int count = 0;
            long privTotal = 0;
            long wsTotal = 0;

            IntPtr snapshot = IntPtr.Zero;
            try
            {
                snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snapshot == INVALID_HANDLE_VALUE || snapshot == IntPtr.Zero)
                {
                    _lastChildStats = (0, 0, 0);
                    return _lastChildStats;
                }

                int rootPid = Environment.ProcessId;
                var parentMap = new Dictionary<int, List<int>>();
                var nameByPid = new Dictionary<int, string>();

                var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                if (Process32FirstW(snapshot, ref entry))
                {
                    do
                    {
                        int pid = unchecked((int)entry.th32ProcessID);
                        int ppid = unchecked((int)entry.th32ParentProcessID);
                        nameByPid[pid] = entry.szExeFile ?? string.Empty;
                        if (!parentMap.TryGetValue(ppid, out var list))
                        {
                            list = new List<int>(4);
                            parentMap[ppid] = list;
                        }
                        list.Add(pid);
                    }
                    while (Process32NextW(snapshot, ref entry));
                }

                var queue = new Queue<int>();
                var visited = new HashSet<int> { rootPid };
                queue.Enqueue(rootPid);
                while (queue.Count > 0)
                {
                    int current = queue.Dequeue();
                    if (!parentMap.TryGetValue(current, out var children))
                    {
                        continue;
                    }
                    for (int i = 0; i < children.Count; i++)
                    {
                        int childPid = children[i];
                        if (!visited.Add(childPid))
                        {
                            continue;
                        }
                        queue.Enqueue(childPid);

                        if (nameByPid.TryGetValue(childPid, out string? name) &&
                            string.Equals(name, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                using var p = Process.GetProcessById(childPid);
                                privTotal += p.PrivateMemorySize64;
                                wsTotal += p.WorkingSet64;
                                count++;
                            }
                            catch (Exception ex)
                            {
                                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
            finally
            {
                if (snapshot != IntPtr.Zero && snapshot != INVALID_HANDLE_VALUE)
                {
                    CloseHandle(snapshot);
                }
            }

            _lastChildStats = (count, privTotal, wsTotal);
            return _lastChildStats;
        }
    }

    private static object ToRedactedDto(MemorySnapshot s) => new
    {
        s.TimestampUtc,
        s.Reason,
        PrivateMb = Math.Round(s.PrivateMb, 2),
        WorkingSetMb = Math.Round(s.WorkingSetMb, 2),
        PeakWorkingSetMb = Math.Round(s.PeakWorkingSetBytes / (1024.0 * 1024.0), 2),
        ManagedHeapMb = Math.Round(s.ManagedHeapMb, 2),
        CommittedMb = Math.Round(s.TotalCommittedBytes / (1024.0 * 1024.0), 2),
        FragmentedMb = Math.Round(s.FragmentedBytes / (1024.0 * 1024.0), 2),
        LohMb = Math.Round(s.LohSizeBytes / (1024.0 * 1024.0), 2),
        LohFragMb = Math.Round(s.LohFragmentedMb, 2),
        MemoryLoadMb = Math.Round(s.MemoryLoadMb, 1),
        PohMb = Math.Round(s.PohSizeBytes / (1024.0 * 1024.0), 2),
        EstimatedGpuMb = Math.Round(s.EstimatedGpuMb, 2),
        s.WebView2ProcessCount,
        WebView2PrivateMb = Math.Round(s.WebView2PrivateMb, 2),
        WebView2WorkingSetMb = Math.Round(s.WebView2WorkingSetBytes / (1024.0 * 1024.0), 2),
        s.ThreadCount,
        s.HandleCount,
        s.UserObjects,
        s.GdiObjects,
        s.Gen0Collections,
        s.Gen1Collections,
        s.Gen2Collections,
        s.PauseTimePercentage
    };

    private sealed class ProviderToken(MemoryDiagnosticsService owner, ProviderEntry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (owner._sync)
            {
                owner._providers.Remove(entry);
            }
        }
    }

    private sealed class NullDisposable : IDisposable
    {
        public static readonly NullDisposable Instance = new();
        public void Dispose() { }
    }
}
