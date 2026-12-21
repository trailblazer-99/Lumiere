using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Microsoft.Win32.SafeHandles;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// 64-bit random-access disk reader using SafeFileHandle and System.IO.RandomAccess
/// to serve 100 GB+ files at arbitrary offsets without buffering or RAM spikes.
/// </summary>
public sealed class RandomAccess64FileReader : IChunkFileReader
{
    public Task<long> GetFileSizeAsync(string canonicalPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(canonicalPath);
        return Task.FromResult(info.Exists ? info.Length : 0L);
    }

    public async Task<int> ReadAsync(string canonicalPath, long offset, Memory<byte> destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (offset < 0 || destination.IsEmpty)
        {
            return 0;
        }

        using SafeFileHandle handle = File.OpenHandle(
            canonicalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            FileOptions.RandomAccess | FileOptions.Asynchronous);

        // Verify the opened kernel handle still resolves to the exact canonical file validated by CanonicalShareGuard (blocks reopen TOCTOU swaps).
        if (OperatingSystem.IsWindows())
        {
            string expectedPath = CanonicalShareGuard.NormalizeExtendedPath(canonicalPath);
            if (!CanonicalShareGuard.TryGetFinalPathFromHandle(handle, out string actualPath) ||
                !string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("File target changed after share containment verification.");
            }
        }

        long length = RandomAccess.GetLength(handle);
        if (offset >= length)
        {
            return 0;
        }

        int maxReadable = (int)Math.Min(destination.Length, length - offset);
        int totalRead = 0;
        while (totalRead < maxReadable)
        {
            int read = await RandomAccess.ReadAsync(
                handle,
                destination.Slice(totalRead, maxReadable - totalRead),
                offset + totalRead,
                ct).ConfigureAwait(false);

            if (read <= 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead;
    }
}
