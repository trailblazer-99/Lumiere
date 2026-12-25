using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Lightweight, zero-blocking startup phase timer for diagnosing cold and warm launch latency.
/// Captures high-resolution <see cref="Stopwatch"/> timestamps from module initialization through
/// first rendered XAML frame, flushing structured summaries to <c>debug.log</c> and a dedicated
/// <c>startup_profile.log</c> asynchronously off the UI thread.
/// </summary>
internal static class StartupProfiler
{
    private readonly record struct Milestone(string Name, long TimestampTicks);

    private const long MaxStartupLogBytes = 2 * 1024 * 1024;
    private static readonly long s_freq = Stopwatch.Frequency;
    private static readonly DateTime s_moduleInitUtc = DateTime.UtcNow;
    private static readonly long s_moduleInitTicks = Stopwatch.GetTimestamp();
    private static readonly Milestone[] s_milestones = new Milestone[96];
    private static int s_count;
    private static int s_flushed;
    private static long s_processLaunchDelayMs;

    internal static string StartupLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LumiereMediaPlayer");

    internal static string StartupLogFilePath => Path.Combine(StartupLogDirectory, "startup_profile.log");

    [ModuleInitializer]
    internal static void OnModuleInitialize()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            var delta = (s_moduleInitUtc - proc.StartTime.ToUniversalTime()).TotalMilliseconds;
            s_processLaunchDelayMs = delta >= 0 && delta < 60_000 ? (long)Math.Round(delta) : 0;
        }
        catch
        {
            s_processLaunchDelayMs = 0;
        }

        Mark("ModuleInit");
    }

    public static void Mark(string name)
    {
        int idx = Interlocked.Increment(ref s_count) - 1;
        if ((uint)idx < (uint)s_milestones.Length)
        {
            s_milestones[idx] = new Milestone(name, Stopwatch.GetTimestamp());
        }
    }

    internal static string ClassifyLaunchType(long procStartToModuleInitMs, double totalWallMs)
    {
        if (procStartToModuleInitMs >= 250)
        {
            return "COLD";
        }
        return totalWallMs >= 2600.0 ? "WARM_SLOW" : "WARM";
    }

    internal static string BuildStartupSummaryLine(
        long procStartToModuleInitMs,
        IReadOnlyList<(string Name, double DeltaMs, double CumMs)> phases,
        string buildConfig,
        bool isPackaged,
        bool hasReadyToRun)
    {
        double managedTotalMs = phases.Count > 0 ? phases[^1].CumMs : 0.0;
        double totalWallMs = procStartToModuleInitMs + managedTotalMs;
        string launchMode = ClassifyLaunchType(procStartToModuleInitMs, totalWallMs);

        var topContributors = new List<(string Label, double DurationMs)>(phases.Count + 1)
        {
            ("ProcStartToModuleInit", procStartToModuleInitMs)
        };
        for (int i = 0; i < phases.Count; i++)
        {
            var p = phases[i];
            if (p.DeltaMs >= 0.5)
            {
                string prevName = i == 0 ? "ModuleInit" : phases[i - 1].Name;
                string label = i == 0 && string.Equals(p.Name, "ModuleInit", StringComparison.Ordinal)
                    ? p.Name
                    : $"{prevName}->{p.Name}";
                topContributors.Add((label, p.DeltaMs));
            }
        }
        topContributors.Sort(static (a, b) => b.DurationMs.CompareTo(a.DurationMs));

        var sb = new StringBuilder(768);
        sb.Append("[StartupProfile][");
        sb.Append(launchMode);
        sb.Append("] Config=");
        sb.Append(buildConfig);
        sb.Append(" | Pkg=");
        sb.Append(isPackaged ? "MSIX" : "Unpackaged");
        sb.Append(" | R2R=");
        sb.Append(hasReadyToRun ? "Yes" : "No");
        sb.Append(" | TotalWall~=");
        sb.Append(totalWallMs.ToString("F0"));
        sb.Append("ms (PreMod=");
        sb.Append(procStartToModuleInitMs);
        sb.Append("ms + Managed=");
        sb.Append(managedTotalMs.ToString("F0"));
        sb.Append("ms) | Top=[");

        int topCount = Math.Min(3, topContributors.Count);
        for (int i = 0; i < topCount; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(topContributors[i].Label);
            sb.Append(':');
            sb.Append(topContributors[i].DurationMs.ToString("F1"));
            sb.Append("ms");
        }
        sb.Append(']');

        foreach (var p in phases)
        {
            sb.Append(" | ");
            sb.Append(p.Name);
            sb.Append('=');
            sb.Append(p.CumMs.ToString("F1"));
            sb.Append("ms(+");
            sb.Append(p.DeltaMs.ToString("F1"));
            sb.Append(')');
        }

        return sb.ToString();
    }

    private static bool DetectReadyToRunCompiled()
    {
        try
        {
            string loc = typeof(StartupProfiler).Assembly.Location;
            if (string.IsNullOrEmpty(loc) || !File.Exists(loc))
            {
                return false;
            }

            using var fs = File.OpenRead(loc);
            using var pe = new PEReader(fs);
            var corHeader = pe.PEHeaders.CorHeader;
            return corHeader != null && corHeader.ManagedNativeHeaderDirectory.Size > 0;
        }
        catch
        {
            return false;
        }
    }

    public static void MarkFirstFrameAndFlushAsync()
    {
        Mark("FirstRender");
        if (Interlocked.CompareExchange(ref s_flushed, 1, 0) != 0)
        {
            return;
        }

        int captured = Math.Min(Volatile.Read(ref s_count), s_milestones.Length);
        _ = Task.Run(() =>
        {
            try
            {
                var phases = new List<(string Name, double DeltaMs, double CumMs)>(captured);
                long prev = s_moduleInitTicks;
                for (int i = 0; i < captured; i++)
                {
                    var m = s_milestones[i];
                    if (m.TimestampTicks <= 0) continue;
                    double deltaMs = (m.TimestampTicks - prev) * 1000.0 / s_freq;
                    double cumMs = (m.TimestampTicks - s_moduleInitTicks) * 1000.0 / s_freq;
                    prev = m.TimestampTicks;

                    if (i == 0 && deltaMs < 0.05) continue;
                    phases.Add((m.Name, deltaMs, cumMs));
                }

#if DEBUG
                const string buildConfig = "Debug";
#else
                const string buildConfig = "Release";
#endif
                bool isPackaged = PackageIdentityHelper.IsPackaged;
                bool hasReadyToRun = DetectReadyToRunCompiled();

                string line = BuildStartupSummaryLine(
                    s_processLaunchDelayMs,
                    phases,
                    buildConfig,
                    isPackaged,
                    hasReadyToRun);

                Debug.WriteLine(line);
                LumiereDiagnosticsLogger.Log(line);

                var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                RollingFileLogger.Enqueue(
                    StartupLogDirectory,
                    "startup_profile.log",
                    "startup_profile.log.old",
                    $"[{timestamp}] {line}\n",
                    MaxStartupLogBytes);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }
}
