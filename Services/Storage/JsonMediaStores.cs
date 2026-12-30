using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services.Storage;

/// <summary>
/// Atomic streaming JSON implementation of <see cref="IPlaybackHistoryStore"/> preserving the
/// existing <c>playback_history.json</c> schema without buffering whole-file UTF-16 strings on the LOH.
/// </summary>
public sealed class JsonPlaybackHistoryStore : IPlaybackHistoryStore
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonPlaybackHistoryStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("History file path is required.", nameof(filePath));
        }

        _filePath = filePath;
    }

    public async Task<MediaItem[]> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return [];
            }

            await using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, useAsync: true);
            if (fs.Length == 0)
            {
                return [];
            }

            return await JsonSerializer.DeserializeAsync<MediaItem[]>(fs, options: null, cancellationToken).ConfigureAwait(false) ?? [];
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            return [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            return [];
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        string tempPath = _filePath + ".tmp";

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(fs, items, options: null, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception cleanupEx)
            {
                ExceptionTelemetry.LogSwallowed(cleanupEx, isExpected: true);
            }

            _ioLock.Release();
        }
    }
}

/// <summary>
/// Atomic streaming JSON implementation of <see cref="IMediaCatalogStore"/> preserving the
/// existing <c>library_cache.json</c> schema without buffering whole-file UTF-16 strings on the LOH.
/// </summary>
public sealed class JsonMediaCatalogStore : IMediaCatalogStore
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonMediaCatalogStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Catalog file path is required.", nameof(filePath));
        }

        _filePath = filePath;
    }

    public async Task<List<MediaItem>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return [];
            }

            await using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 32 * 1024, useAsync: true);
            if (fs.Length == 0)
            {
                return [];
            }

            return await JsonSerializer.DeserializeAsync<List<MediaItem>>(fs, options: null, cancellationToken).ConfigureAwait(false) ?? [];
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            return [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            return [];
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        string tempPath = _filePath + ".tmp";

        await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 32 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(fs, items, options: null, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception cleanupEx)
            {
                ExceptionTelemetry.LogSwallowed(cleanupEx, isExpected: true);
            }

            _ioLock.Release();
        }
    }
}
