using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;

namespace Lumiere.Infrastructure.Streaming.PlaybackBridge;

/// <summary>
/// Ephemeral localhost-only HTTP/1.1 byte-range and fMP4/HLS segment server feeding Lumiere's native MediaPlayer.
/// Cancels active P2P reads immediately when MediaPlayer drops a socket upon user scrub/seek.
/// </summary>
public sealed class LoopbackRangeHttpServer : ILocalHttpStreamBridge
{
    private abstract record RegisteredRoute(Guid SessionId, string Token);

    private sealed record DirectRoute(
        Guid SessionId,
        string Token,
        long TotalBytes,
        string ContentType,
        Func<long, int, CancellationToken, Task<ReadOnlyMemory<byte>>> ReadRangeAsync) : RegisteredRoute(SessionId, Token);

    private sealed record VariableRoute(
        Guid SessionId,
        string Token,
        double TotalDurationSeconds,
        double SegmentDurationSeconds,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> GetInitAsync,
        Func<int, CancellationToken, Task<ReadOnlyMemory<byte>>> GetSegmentAsync) : RegisteredRoute(SessionId, Token);

    private sealed record SubtitleRoute(
        Guid SessionId,
        string Token,
        string Format,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> ReadSubtitleAsync) : RegisteredRoute(SessionId, Token);

    private readonly TcpListener _listener;
    private readonly int _port;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentDictionary<string, RegisteredRoute> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, List<string>> _sessionKeys = new();

    public LoopbackRangeHttpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(64);
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync(_shutdownCts.Token);
    }

    public int Port => _port;

    public Uri RegisterDirectStream(
        Guid sessionId,
        string sessionToken,
        long totalBytes,
        string contentType,
        Func<long, int, CancellationToken, Task<ReadOnlyMemory<byte>>> readRangeAsync)
    {
        string path = $"/direct/{sessionId:N}";
        _routes[path] = new DirectRoute(sessionId, sessionToken, totalBytes, contentType, readRangeAsync);
        TrackSessionKey(sessionId, path);
        return new Uri($"http://127.0.0.1:{_port}{path}?token={Uri.EscapeDataString(sessionToken)}");
    }

    public Uri RegisterVariableStream(
        Guid sessionId,
        string sessionToken,
        double totalDurationSeconds,
        double segmentDurationSeconds,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> getInitSegmentAsync,
        Func<int, CancellationToken, Task<ReadOnlyMemory<byte>>> getMediaSegmentAsync)
    {
        string key = $"/variable/{sessionId:N}";
        _routes[key] = new VariableRoute(sessionId, sessionToken, totalDurationSeconds, segmentDurationSeconds, getInitSegmentAsync, getMediaSegmentAsync);
        TrackSessionKey(sessionId, key);
        return new Uri($"http://127.0.0.1:{_port}{key}/playlist.m3u8?token={Uri.EscapeDataString(sessionToken)}");
    }

    public Uri RegisterSubtitle(
        Guid sessionId,
        string sessionToken,
        Guid subtitleId,
        string format,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> readSubtitleAsync)
    {
        string ext = string.IsNullOrWhiteSpace(format) ? "srt" : format.Trim().TrimStart('.').ToLowerInvariant();
        if (ext is not ("srt" or "vtt" or "ass" or "ssa")) ext = "srt";
        string path = $"/sub/{sessionId:N}/{subtitleId:N}.{ext}";
        _routes[path] = new SubtitleRoute(sessionId, sessionToken, ext, readSubtitleAsync);
        TrackSessionKey(sessionId, path);
        return new Uri($"http://127.0.0.1:{_port}{path}?token={Uri.EscapeDataString(sessionToken)}");
    }

    public void UnregisterSession(Guid sessionId)
    {
        if (_sessionKeys.TryRemove(sessionId, out var keys))
        {
            foreach (var key in keys)
            {
                _routes.TryRemove(key, out _);
            }
        }
    }

    private void TrackSessionKey(Guid sessionId, string key)
    {
        var list = _sessionKeys.GetOrAdd(sessionId, _ => new List<string>());
        lock (list)
        {
            list.Add(key);
        }
    }

    private readonly SemaphoreSlim _connectionGate = new(32, 32);

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (!_connectionGate.Wait(0))
                {
                    client.Dispose();
                    continue;
                }

                client.NoDelay = true;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(client, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _connectionGate.Release();
                    }
                }, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        {
            using var stream = client.GetStream();
            using var socketCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);

            try
            {
                var request = await ReadHttpRequestAsync(stream, socketCts.Token).ConfigureAwait(false);
                if (request == null)
                {
                    return;
                }

                var (method, path, token, rangeHeader, hostHeader, badRequest) = request.Value;
                if (badRequest)
                {
                    await WriteStatusAsync(stream, "400 Bad Request", socketCts.Token).ConfigureAwait(false);
                    return;
                }

                if (!IsAllowedLoopbackHost(hostHeader))
                {
                    await WriteStatusAsync(stream, "403 Forbidden", socketCts.Token).ConfigureAwait(false);
                    return;
                }

                if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteStatusAsync(stream, "405 Method Not Allowed", socketCts.Token).ConfigureAwait(false);
                    return;
                }

                if (path.StartsWith("/direct/", StringComparison.OrdinalIgnoreCase) &&
                    _routes.TryGetValue(path, out var directObj) && directObj is DirectRoute direct)
                {
                    if (!ValidateToken(direct.Token, token))
                    {
                        await WriteStatusAsync(stream, "403 Forbidden", socketCts.Token).ConfigureAwait(false);
                        return;
                    }

                    await ServeDirectRangeAsync(stream, method, direct, rangeHeader, socketCts.Token).ConfigureAwait(false);
                    return;
                }

                if (path.StartsWith("/variable/", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 3)
                    {
                        string routeKey = $"/{parts[0]}/{parts[1]}";
                        if (_routes.TryGetValue(routeKey, out var varObj) && varObj is VariableRoute variable)
                        {
                            if (!ValidateToken(variable.Token, token))
                            {
                                await WriteStatusAsync(stream, "403 Forbidden", socketCts.Token).ConfigureAwait(false);
                                return;
                            }

                            await ServeVariableAsync(stream, method, parts[2], variable, socketCts.Token).ConfigureAwait(false);
                            return;
                        }
                    }
                }

                if (path.StartsWith("/sub/", StringComparison.OrdinalIgnoreCase) &&
                    _routes.TryGetValue(path, out var subObj) && subObj is SubtitleRoute sub)
                {
                    if (!ValidateToken(sub.Token, token))
                    {
                        await WriteStatusAsync(stream, "403 Forbidden", socketCts.Token).ConfigureAwait(false);
                        return;
                    }

                    var subBytes = await sub.ReadSubtitleAsync(socketCts.Token).ConfigureAwait(false);
                    if (subBytes.IsEmpty)
                    {
                        await WriteStatusAsync(stream, "404 Not Found", socketCts.Token).ConfigureAwait(false);
                        return;
                    }
                    string mime = sub.Format.ToLowerInvariant() switch
                    {
                        "vtt" => "text/vtt; charset=utf-8",
                        "ass" or "ssa" => "text/x-ssa; charset=utf-8",
                        _ => "application/x-subrip; charset=utf-8"
                    };
                    if (string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteBytesResponseAsync(stream, "200 OK", mime, ReadOnlyMemory<byte>.Empty, socketCts.Token).ConfigureAwait(false);
                        return;
                    }
                    await WriteBytesResponseAsync(stream, "200 OK", mime, subBytes, socketCts.Token).ConfigureAwait(false);
                    return;
                }

                await WriteStatusAsync(stream, "404 Not Found", socketCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Socket closed or seek-cancelled by WMF.
            }
        }
    }

    private static async Task ServeDirectRangeAsync(
        NetworkStream stream,
        string method,
        DirectRoute direct,
        string? rangeHeader,
        CancellationToken ct)
    {
        long total = direct.TotalBytes;
        long start = 0;
        long end = Math.Max(0, total - 1);
        bool isPartial = false;

        if (!string.IsNullOrWhiteSpace(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            string spec = rangeHeader["bytes=".Length..].Trim();
            int dash = spec.IndexOf('-');
            if (dash >= 0)
            {
                string sPart = spec[..dash];
                string ePart = spec[(dash + 1)..];
                if (long.TryParse(sPart, out long parsedStart))
                {
                    start = Math.Clamp(parsedStart, 0, Math.Max(0, total - 1));
                    end = long.TryParse(ePart, out long parsedEnd) ? Math.Clamp(parsedEnd, start, Math.Max(0, total - 1)) : Math.Max(0, total - 1);
                    isPartial = true;
                }
                else if (long.TryParse(ePart, out long suffixLen) && suffixLen > 0)
                {
                    start = Math.Max(0, total - suffixLen);
                    end = Math.Max(0, total - 1);
                    isPartial = true;
                }
            }
        }

        long responseLength = total <= 0 ? 0 : (end - start + 1);
        string status = isPartial ? "206 Partial Content" : "200 OK";

        string safeContentType = direct.ContentType.Replace("\r", string.Empty).Replace("\n", string.Empty);
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {status}\r\n");
        sb.Append($"Content-Type: {safeContentType}\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Cross-Origin-Resource-Policy: same-origin\r\n");
        sb.Append($"Content-Length: {responseLength}\r\n");
        if (isPartial)
        {
            sb.Append($"Content-Range: bytes {start}-{end}/{total}\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);

        if (string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) || responseLength == 0)
        {
            return;
        }

        long cursor = start;
        const int SliceSize = 1024 * 1024; // 1 MiB HTTP write slices
        while (cursor <= end && !ct.IsCancellationRequested)
        {
            int toRead = (int)Math.Min(SliceSize, end - cursor + 1);
            var chunk = await direct.ReadRangeAsync(cursor, toRead, ct).ConfigureAwait(false);
            if (chunk.IsEmpty)
            {
                break;
            }

            await stream.WriteAsync(chunk, ct).ConfigureAwait(false);
            cursor += chunk.Length;
        }
    }

    private static async Task ServeVariableAsync(
        NetworkStream stream,
        string method,
        string leaf,
        VariableRoute variable,
        CancellationToken ct)
    {
        bool isHead = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
        string tokenParam = Uri.EscapeDataString(variable.Token);

        if (string.Equals(leaf, "playlist.m3u8", StringComparison.OrdinalIgnoreCase))
        {
            double safeSegDur = double.IsFinite(variable.SegmentDurationSeconds) && variable.SegmentDurationSeconds >= 0.2
                ? variable.SegmentDurationSeconds
                : 2.0;
            double safeTotalDur = double.IsFinite(variable.TotalDurationSeconds) && variable.TotalDurationSeconds > 0
                ? variable.TotalDurationSeconds
                : safeSegDur;
            int segCount = Math.Clamp((int)Math.Ceiling(safeTotalDur / safeSegDur), 1, 50_000);
            var sb = new StringBuilder();
            sb.AppendLine("#EXTM3U");
            sb.AppendLine("#EXT-X-VERSION:7");
            sb.AppendLine($"#EXT-X-TARGETDURATION:{(int)Math.Ceiling(safeSegDur)}");
            sb.AppendLine("#EXT-X-MEDIA-SEQUENCE:0");
            sb.AppendLine("#EXT-X-PLAYLIST-TYPE:VOD");
            sb.AppendLine($"#EXT-X-MAP:URI=\"init.mp4?token={tokenParam}\"");

            for (int i = 0; i < segCount; i++)
            {
                double remaining = Math.Max(0.2, safeTotalDur - (i * safeSegDur));
                double dur = Math.Min(safeSegDur, remaining);
                sb.AppendLine($"#EXTINF:{dur:F3},");
                sb.AppendLine($"seg_{i}.m4s?token={tokenParam}");
            }

            sb.AppendLine("#EXT-X-ENDLIST");
            byte[] m3u8 = Encoding.UTF8.GetBytes(sb.ToString());
            await WriteBytesResponseAsync(stream, "200 OK", "application/vnd.apple.mpegurl", isHead ? ReadOnlyMemory<byte>.Empty : m3u8, m3u8.Length, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(leaf, "init.mp4", StringComparison.OrdinalIgnoreCase))
        {
            if (isHead)
            {
                await WriteBytesResponseAsync(stream, "200 OK", "video/mp4", ReadOnlyMemory<byte>.Empty, 0, ct).ConfigureAwait(false);
                return;
            }
            var init = await variable.GetInitAsync(ct).ConfigureAwait(false);
            await WriteBytesResponseAsync(stream, "200 OK", "video/mp4", init, init.Length, ct).ConfigureAwait(false);
            return;
        }

        if (leaf.StartsWith("seg_", StringComparison.OrdinalIgnoreCase) &&
            leaf.EndsWith(".m4s", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(leaf[4..^4], out int seq))
        {
            if (isHead)
            {
                await WriteBytesResponseAsync(stream, "200 OK", "video/mp4", ReadOnlyMemory<byte>.Empty, 0, ct).ConfigureAwait(false);
                return;
            }
            var seg = await variable.GetSegmentAsync(seq, ct).ConfigureAwait(false);
            if (seg.IsEmpty)
            {
                await WriteStatusAsync(stream, "404 Not Found", ct).ConfigureAwait(false);
                return;
            }
            await WriteBytesResponseAsync(stream, "200 OK", "video/mp4", seg, seg.Length, ct).ConfigureAwait(false);
            return;
        }

        await WriteStatusAsync(stream, "404 Not Found", ct).ConfigureAwait(false);
    }

    private static async Task<(string Method, string Path, string Token, string? Range, string? Host, bool BadRequest)?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(8192);
        try
        {
        int total = 0;
        while (total < 8192)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, 8192 - total), readTimeoutCts.Token).ConfigureAwait(false);
            if (n <= 0)
            {
                return null;
            }

            total += n;
            string soFar = Encoding.ASCII.GetString(buffer, 0, total);
            int headerEnd = soFar.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd >= 0)
            {
                string rawHeaders = soFar[..headerEnd];
                string[] lines = rawHeaders.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return null;

                string[] reqLine = lines[0].Split(' ');
                if (reqLine.Length < 2) return null;

                string method = reqLine[0];
                string target = reqLine[1];
                string path = target;
                string token = string.Empty;
                bool sawToken = false;

                int q = target.IndexOf('?');
                if (q >= 0)
                {
                    path = target[..q];
                    string query = target[(q + 1)..];
                    foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (pair.StartsWith("token=", StringComparison.OrdinalIgnoreCase))
                        {
                            if (sawToken)
                            {
                                return (method, path, string.Empty, null, null, true);
                            }

                            sawToken = true;
                            try
                            {
                                token = Uri.UnescapeDataString(pair["token=".Length..]);
                            }
                            catch (UriFormatException)
                            {
                                return (method, path, string.Empty, null, null, true);
                            }
                        }
                    }
                }

                string? range = null;
                string? host = null;
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                    {
                        range = lines[i]["Range:".Length..].Trim();
                    }
                    else if (lines[i].StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                    {
                        host = lines[i]["Host:".Length..].Trim();
                    }
                }

                return (method, path, token, range, host, false);
            }
        }

        return null;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private bool IsAllowedLoopbackHost(string? hostHeader)
    {
        if (string.IsNullOrWhiteSpace(hostHeader))
        {
            return true;
        }

        return string.Equals(hostHeader, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostHeader, $"localhost:{Port}", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostHeader, $"[::1]:{Port}", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostHeader, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostHeader, "localhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(hostHeader, "[::1]", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidateToken(string expected, string actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(actual));
    }

    private static Task WriteBytesResponseAsync(NetworkStream stream, string status, string contentType, ReadOnlyMemory<byte> payload, CancellationToken ct) =>
        WriteBytesResponseAsync(stream, status, contentType, payload, payload.Length, ct);

    private static Task WriteBytesResponseAsync(NetworkStream stream, string status, string contentType, ReadOnlyMemory<byte> payload, int contentLength, CancellationToken ct)
    {
        string safeContentType = contentType.Replace("\r", string.Empty).Replace("\n", string.Empty);
        string headers = $"HTTP/1.1 {status}\r\nContent-Type: {safeContentType}\r\nAccept-Ranges: bytes\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nCross-Origin-Resource-Policy: same-origin\r\nContent-Length: {contentLength}\r\nConnection: close\r\n\r\n";
        return WriteHeaderAndBodyAsync(stream, Encoding.ASCII.GetBytes(headers), payload, ct);
    }

    private static async Task WriteHeaderAndBodyAsync(NetworkStream stream, byte[] headerBytes, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (!body.IsEmpty)
        {
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        }
    }

    private static Task WriteStatusAsync(NetworkStream stream, string status, CancellationToken ct)
    {
        byte[] bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        return stream.WriteAsync(bytes, ct).AsTask();
    }

    public ValueTask DisposeAsync()
    {
        try { _shutdownCts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _shutdownCts.Dispose();
        _routes.Clear();
        _sessionKeys.Clear();
        return ValueTask.CompletedTask;
    }
}
