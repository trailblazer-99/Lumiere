using System;
using System.IO;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Services.Streaming
{
    public static class AntiGravityLogger
    {
        private const long MaxLogBytes = 2 * 1024 * 1024;
        private static readonly string LogDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LumiereMediaPlayer");

        public static void Log(string message)
        {
            try
            {
                var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                RollingFileLogger.Enqueue(LogDir, "debug.log", "debug.log.old", $"[{timestamp}] {message}\n", MaxLogBytes);
            }
            catch { }
        }

        public static void Clear()
        {
            try
            {
                var logPath = Path.Combine(LogDir, "debug.log");
                if (File.Exists(logPath))
                {
                    File.Delete(logPath);
                }
            }
            catch { }
        }
    }
}
