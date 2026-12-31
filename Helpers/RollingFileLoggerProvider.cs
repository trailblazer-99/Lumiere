using System;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// <see cref="ILoggerProvider"/> bridging <c>Microsoft.Extensions.Logging</c> onto the bounded,
/// single-writer <see cref="RollingFileLogger"/> (<c>debug.log</c>, 2 MB rollover).
/// </summary>
public sealed class RollingFileLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly string _directoryPath;
    private readonly string _fileName;
    private readonly string _backupFileName;
    private readonly long _maxBytes;
    private readonly LogLevel _minLevel;
    private IExternalScopeProvider? _scopeProvider;
    private bool _disposed;

    public RollingFileLoggerProvider(
        string? directoryPath = null,
        string fileName = "debug.log",
        string backupFileName = "debug.log.old",
        long maxBytes = RollingFileLogger.DefaultMaxBytes,
        LogLevel minLevel = LogLevel.Information)
    {
        _directoryPath = string.IsNullOrWhiteSpace(directoryPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LumiereMediaPlayer")
            : directoryPath;
        _fileName = string.IsNullOrWhiteSpace(fileName) ? "debug.log" : fileName;
        _backupFileName = string.IsNullOrWhiteSpace(backupFileName) ? _fileName + ".old" : backupFileName;
        _maxBytes = maxBytes > 0 ? maxBytes : RollingFileLogger.DefaultMaxBytes;
        _minLevel = minLevel;
    }

    public string LogDirectory => _directoryPath;
    public string LogFilePath => Path.Combine(_directoryPath, _fileName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider)
    {
        _scopeProvider = scopeProvider;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new RollingFileLoggerInstance(this, ShortenCategory(categoryName));
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private void WriteEntry(string category, LogLevel level, string message, Exception? exception)
    {
        if (_disposed || level < _minLevel || level == LogLevel.None)
        {
            return;
        }

        var sb = new StringBuilder(160 + message.Length);
        sb.Append('[')
          .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append("] [")
          .Append(FormatLevel(level))
          .Append("] [")
          .Append(category)
          .Append(']');

        _scopeProvider?.ForEachScope((scope, builder) =>
        {
            if (scope != null)
            {
                builder.Append(" [").Append(scope).Append(']');
            }
        }, sb);

        if (!string.IsNullOrEmpty(message))
        {
            sb.Append(' ').Append(message);
        }

        if (exception != null)
        {
            sb.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
        }

        sb.Append('\n');
        RollingFileLogger.Enqueue(_directoryPath, _fileName, _backupFileName, sb.ToString(), _maxBytes);
    }

    private static string ShortenCategory(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return "App";
        }

        int lastDot = categoryName.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < categoryName.Length
            ? categoryName[(lastDot + 1)..]
            : categoryName;
    }

    private static string FormatLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "INF"
    };

    private sealed class RollingFileLoggerInstance(RollingFileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            => owner._scopeProvider?.Push(state);

        public bool IsEnabled(LogLevel logLevel)
            => !owner._disposed && logLevel >= owner._minLevel && logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            string message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception == null)
            {
                return;
            }

            owner.WriteEntry(category, logLevel, message, exception);
        }
    }
}
