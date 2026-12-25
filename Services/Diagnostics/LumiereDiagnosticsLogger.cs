using System;
using System.IO;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Services.Diagnostics;

/// <summary>
/// Rolling disk diagnostics sink writing structured timestamped lines into
/// <c>%APPDATA%\LumiereMediaPlayer\debug.log</c> via <see cref="RollingFileLogger"/>.
/// </summary>
public static class LumiereDiagnosticsLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LumiereMediaPlayer");

    public static string LogDirectory => LogDir;
    public static string LogFilePath => Path.Combine(LogDir, "debug.log");

    public static void Log(string message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return;
        }

        try
        {
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            RollingFileLogger.Enqueue(LogDir, "debug.log", "debug.log.old", $"[{timestamp}] {message}\n", MaxLogBytes);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LumiereDiagnosticsLogger.Log] {ex.Message}");
        }
    }

    public static void Clear()
    {
        try
        {
            string logPath = Path.Combine(LogDir, "debug.log");
            if (File.Exists(logPath))
            {
                File.Delete(logPath);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LumiereDiagnosticsLogger.Clear] {ex.Message}");
        }
    }
}
