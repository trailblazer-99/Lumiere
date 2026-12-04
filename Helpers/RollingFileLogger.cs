using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Bounded single-writer asynchronous log writer with file size rollover.
/// Prevents per-line Task.Run thread-pool churn and coalesces burst appends per file.
/// </summary>
internal static class RollingFileLogger
{
    internal const long DefaultMaxBytes = 2L * 1024L * 1024L;

    private readonly record struct LogWorkItem(
        string DirectoryPath,
        string FileName,
        string? BackupFileName,
        string Content,
        long MaxBytes,
        TaskCompletionSource<bool>? FlushSignal);

    private static readonly Channel<LogWorkItem> s_channel = Channel.CreateBounded<LogWorkItem>(
        new BoundedChannelOptions(2048)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    private static int s_workerStarted;

    /// <summary>
    /// Enqueues a log entry for asynchronous batched writing with size-based rollover.
    /// </summary>
    public static void Enqueue(
        string directoryPath,
        string fileName,
        string? backupFileName,
        string content,
        long maxBytes = DefaultMaxBytes)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || string.IsNullOrWhiteSpace(fileName) || string.IsNullOrEmpty(content))
        {
            return;
        }

        EnsureWorkerStarted();
        s_channel.Writer.TryWrite(new LogWorkItem(
            directoryPath,
            fileName,
            backupFileName,
            content,
            maxBytes > 0 ? maxBytes : DefaultMaxBytes,
            null));
    }

    /// <summary>
    /// Waits until all previously enqueued log entries have been flushed to disk (or timeout elapses).
    /// </summary>
    public static async Task FlushAsync(TimeSpan timeout)
    {
        if (Volatile.Read(ref s_workerStarted) == 0)
        {
            return;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!s_channel.Writer.TryWrite(new LogWorkItem(string.Empty, string.Empty, null, string.Empty, DefaultMaxBytes, tcs)))
        {
            return;
        }

        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await tcs.Task.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Ignore timeout on shutdown / bounded flush
        }
    }

    private static void EnsureWorkerStarted()
    {
        if (Interlocked.CompareExchange(ref s_workerStarted, 1, 0) == 0)
        {
            _ = Task.Run(ProcessQueueAsync);
        }
    }

    private static async Task ProcessQueueAsync()
    {
        var reader = s_channel.Reader;
        var batchByPath = new Dictionary<string, (string Dir, string Backup, long MaxBytes, StringBuilder Text)>(StringComparer.OrdinalIgnoreCase);
        var flushSignals = new List<TaskCompletionSource<bool>>();

        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            batchByPath.Clear();
            flushSignals.Clear();

            while (reader.TryRead(out var item))
            {
                if (item.FlushSignal != null)
                {
                    flushSignals.Add(item.FlushSignal);
                    continue;
                }

                string fullPath = Path.Combine(item.DirectoryPath, item.FileName);
                if (!batchByPath.TryGetValue(fullPath, out var entry))
                {
                    entry = (
                        item.DirectoryPath,
                        item.BackupFileName ?? (item.FileName + ".bak"),
                        item.MaxBytes,
                        new StringBuilder(item.Content.Length));
                }
                else if (item.MaxBytes < entry.MaxBytes)
                {
                    entry.MaxBytes = item.MaxBytes;
                }
                entry.Text.Append(item.Content);
                batchByPath[fullPath] = entry;
            }

            foreach (var kvp in batchByPath)
            {
                try
                {
                    var (dir, backupName, maxBytes, text) = kvp.Value;
                    Directory.CreateDirectory(dir);
                    var info = new FileInfo(kvp.Key);
                    if (info.Exists && info.Length >= maxBytes)
                    {
                        File.Move(kvp.Key, Path.Combine(dir, backupName), overwrite: true);
                    }
                    File.AppendAllText(kvp.Key, text.ToString());
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[RollingFileLogger] Write failed for {kvp.Key}: {ex.Message}");
                }
            }

            for (int i = 0; i < flushSignals.Count; i++)
            {
                flushSignals[i].TrySetResult(true);
            }
        }
    }
}
