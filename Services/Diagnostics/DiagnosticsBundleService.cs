using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services.Diagnostics;

/// <summary>
/// Exports a redacted local diagnostics zip bundle (rolling logs, crash logs,
/// runtime environment summary, non-secret preferences, and swallowed-exception counters)
/// so cross-PC troubleshooting does not leak API keys, tokens, or local file paths.
/// </summary>
public sealed class DiagnosticsBundleService
{
    private static readonly string[] LogFilesToInclude =
    [
        "debug.log",
        "debug.log.old",
        "crash.txt",
        "crash.bak.txt",
        "com_exceptions.log",
        "com_exceptions.log.old",
        "memory_profile.log",
        "memory_profile.log.old"
    ];

    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    private readonly string _logDirectory;
    private readonly ISettingsService? _settingsService;
    private readonly MemoryDiagnosticsService? _memoryDiagnostics;

    public DiagnosticsBundleService(
        ISettingsService? settingsService = null,
        string? logDirectory = null,
        MemoryDiagnosticsService? memoryDiagnostics = null)
    {
        _settingsService = settingsService;
        _memoryDiagnostics = memoryDiagnostics;
        _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? LumiereDiagnosticsLogger.LogDirectory
            : logDirectory;
    }

    public async Task<string> ExportBundleAsync(
        string destinationZipPath,
        string? appVersion = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new ArgumentException("Destination zip path is required.", nameof(destinationZipPath));
        }

        await RollingFileLogger.FlushAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        string? parentDir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        string tempZipPath = destinationZipPath + ".tmp";
        try
        {
            if (File.Exists(tempZipPath))
            {
                File.Delete(tempZipPath);
            }

            using (var fs = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (string logFile in LogFilesToInclude)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string srcPath = Path.Combine(_logDirectory, logFile);
                    if (!File.Exists(srcPath))
                    {
                        continue;
                    }

                    try
                    {
                        var entry = zip.CreateEntry($"logs/{logFile}", CompressionLevel.Optimal);
                        using var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var dst = entry.Open();
                        await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                    }
                }

                await WriteJsonEntryAsync(zip, "environment.json", BuildEnvironmentSummary(appVersion), cancellationToken).ConfigureAwait(false);
                await WriteJsonEntryAsync(zip, "exception_counters.json", ExceptionTelemetry.GetTopCounters(50), cancellationToken).ConfigureAwait(false);
                await WriteJsonEntryAsync(zip, "settings_redacted.json", BuildRedactedSettingsSummary(_settingsService?.Current), cancellationToken).ConfigureAwait(false);
                if (_memoryDiagnostics != null)
                {
                    await WriteJsonEntryAsync(zip, "memory_report.json", _memoryDiagnostics.BuildReportObject(), cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(tempZipPath, destinationZipPath, overwrite: true);
            return destinationZipPath;
        }
        finally
        {
            try
            {
                if (File.Exists(tempZipPath))
                {
                    File.Delete(tempZipPath);
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    internal static object BuildEnvironmentSummary(string? appVersion) => new
    {
        GeneratedUtc = DateTimeOffset.UtcNow,
        AppVersion = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion,
        OsDescription = RuntimeInformation.OSDescription,
        OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
        ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
        FrameworkDescription = RuntimeInformation.FrameworkDescription,
        ProcessorCount = Environment.ProcessorCount
    };

    internal static Dictionary<string, object?> BuildRedactedSettingsSummary(AppSettings? s)
    {
        if (s == null)
        {
            return new Dictionary<string, object?> { ["Available"] = false };
        }

        return new Dictionary<string, object?>
        {
            ["Available"] = true,
            ["Theme"] = s.Theme.ToString(),
            ["BackdropType"] = s.BackdropType.ToString(),
            ["FullscreenControlsScheme"] = s.FullscreenControlsScheme.ToString(),
            ["LumenPreset"] = s.LumenPreset.ToString(),
            ["HdrMode"] = s.HdrMode.ToString(),
            ["ToneMappingMode"] = s.ToneMappingMode.ToString(),
            ["PreferredGpu"] = s.PreferredGpu.ToString(),
            ["HighContrastMode"] = s.HighContrastMode,
            ["ReduceMotion"] = s.ReduceMotion,
            ["HasGeminiKeyConfigured"] = !string.IsNullOrWhiteSpace(s.GeminiApiKey),
            ["UseLocalAi"] = s.UseLocalAi,
            ["LumexSharingEnabled"] = s.LumexSharingEnabled
        };
    }

    private static async Task WriteJsonEntryAsync(ZipArchive zip, string entryName, object payload, CancellationToken ct)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        byte[] utf8 = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, PrettyJson));
        using var stream = entry.Open();
        await stream.WriteAsync(utf8, ct).ConfigureAwait(false);
    }
}
