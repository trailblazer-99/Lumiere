using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// Pure-C#, zero-dependency lazy Matroska (MKV) subtitle extractor.
/// Scans only container headers at index time and seeks past video/audio Cluster payloads during extraction.
/// Supports text subtitle codecs (S_TEXT/UTF8 -> srt, S_TEXT/ASS -> ass, S_TEXT/SSA -> ssa).
/// Bitmap subtitle codecs (S_HDMV/PGS, S_VOBSUB) are intentionally skipped because WinRT TimedTextSource is text-only.
/// </summary>
public sealed class MatroskaSubtitleExtractor : IEmbeddedSubtitleExtractor
{
    public const int MaxSubtitleOutputBytes = 16 * 1024 * 1024;
    private const int IdEbml = 0x1A45DFA3;
    private const int IdSegment = 0x18538067;
    private const int IdInfo = 0x1549A966;
    private const int IdTimecodeScale = 0x2AD7B1;
    private const int IdTracks = 0x1654AE6B;
    private const int IdTrackEntry = 0xAE;
    private const int IdTrackNumber = 0xD7;
    private const int IdTrackType = 0x83;
    private const int IdCodecId = 0x86;
    private const int IdCodecPrivate = 0x63A2;
    private const int IdLanguage = 0x22B59C;
    private const int IdLanguageIetf = 0x22B59D;
    private const int IdName = 0x536E;
    private const int IdFlagDefault = 0x88;
    private const int IdFlagForced = 0x55AA;
    private const int IdCluster = 0x1F43B675;
    private const int IdTimestamp = 0xE7;
    private const int IdBlockGroup = 0xA0;
    private const int IdBlock = 0xA1;
    private const int IdSimpleBlock = 0xA3;
    private const int IdBlockDuration = 0x9B;

    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, Task<string?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    public MatroskaSubtitleExtractor(string? cacheDirectory = null)
    {
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LumiereMediaPlayer",
                "Lumex",
                "subs")
            : cacheDirectory;
    }

    public readonly record struct MkvSubtitleTrackHeader(
        int TrackNumber,
        string CodecId,
        string OutputFormat,
        string Language,
        string Name,
        bool IsDefault,
        bool IsForced,
        byte[]? CodecPrivate);

    private readonly record struct RawCue(long StartMs, long? DurationMs, string Text);

    public static string? MapCodecIdToFormat(string? codecId)
    {
        if (string.IsNullOrWhiteSpace(codecId)) return null;
        if (codecId.Equals("S_TEXT/UTF8", StringComparison.OrdinalIgnoreCase)) return "srt";
        if (codecId.Equals("S_TEXT/ASS", StringComparison.OrdinalIgnoreCase)) return "ass";
        if (codecId.Equals("S_TEXT/SSA", StringComparison.OrdinalIgnoreCase)) return "ssa";
        return null;
    }

    public Task<string?> GetOrExtractSubtitlePathAsync(
        Guid virtualMediaId,
        string canonicalMediaPath,
        int trackNumber,
        string format,
        long fileSize,
        DateTimeOffset lastModifiedUtc,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(canonicalMediaPath) || !File.Exists(canonicalMediaPath))
        {
            return Task.FromResult<string?>(null);
        }

        string safeFormat = format.Trim().TrimStart('.').ToLowerInvariant();
        if (safeFormat is not ("srt" or "ass" or "ssa"))
        {
            return Task.FromResult<string?>(null);
        }

        Directory.CreateDirectory(_cacheDirectory);
        string cacheFileName = $"{virtualMediaId:N}_{trackNumber}_{fileSize}_{lastModifiedUtc.UtcTicks}.{safeFormat}";
        string cachePath = Path.Combine(_cacheDirectory, cacheFileName);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
        {
            return Task.FromResult<string?>(cachePath);
        }

        Task<string?> sharedTask = _inFlight.GetOrAdd(cachePath, key => Task.Run(async () =>
        {
            try
            {
                bool ok = await ExtractTrackToFileAsync(canonicalMediaPath, trackNumber, safeFormat, key, CancellationToken.None)
                    .ConfigureAwait(false);
                return ok ? key : null;
            }
            finally
            {
                _inFlight.TryRemove(key, out _);
            }
        }));

        return sharedTask.WaitAsync(ct);
    }

    public static List<MkvSubtitleTrackHeader> EnumerateTextSubtitleTracks(string mkvPath)
    {
        var tracks = new List<MkvSubtitleTrackHeader>();
        if (string.IsNullOrWhiteSpace(mkvPath) || !File.Exists(mkvPath))
        {
            return tracks;
        }

        try
        {
            using var fs = new FileStream(mkvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192);
            ParseHeader(fs, out _, tracks);
        }
        catch { }

        return tracks;
    }

    public static async Task<bool> ExtractTrackToFileAsync(
        string mkvPath,
        int trackNumber,
        string outputFormat,
        string outputPath,
        CancellationToken ct = default)
    {
        string safeFormat = outputFormat.Trim().TrimStart('.').ToLowerInvariant();
        if (safeFormat is not ("srt" or "ass" or "ssa"))
        {
            return false;
        }

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            long timecodeScaleNs = 1_000_000L;
            byte[]? codecPrivate = null;
            var cues = new List<RawCue>(512);

            await Task.Run(() =>
            {
                using var fs = new FileStream(mkvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
                long fileLen = fs.Length;
                if (fileLen < 16) return;

                var trackHeaders = new List<MkvSubtitleTrackHeader>();
                long segmentDataStart = ParseHeader(fs, out timecodeScaleNs, trackHeaders);
                if (segmentDataStart < 0) return;

                foreach (var t in trackHeaders)
                {
                    if (t.TrackNumber == trackNumber)
                    {
                        codecPrivate = t.CodecPrivate;
                        break;
                    }
                }

                // Walk top-level Segment children from start of Segment payload.
                fs.Seek(segmentDataStart, SeekOrigin.Begin);
                Span<byte> peekBuf = stackalloc byte[16];
                while (fs.Position < fileLen - 2)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!TryReadEbmlIdAndSize(fs, out int childId, out long childSize))
                    {
                        break;
                    }

                    long childEnd = childSize >= 0 ? Math.Min(fileLen, fs.Position + childSize) : fileLen;
                    if (childId != IdCluster)
                    {
                        if (childSize < 0) break;
                        fs.Seek(childEnd, SeekOrigin.Begin);
                        continue;
                    }

                    long clusterTimestamp = 0;
                    while (fs.Position < childEnd - 1)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!TryReadEbmlIdAndSize(fs, out int elemId, out long elemSize))
                        {
                            break;
                        }

                        if (elemSize < 0)
                        {
                            break;
                        }

                        long elemStart = fs.Position;
                        long elemEnd = Math.Min(childEnd, elemStart + elemSize);

                        if (elemId == IdTimestamp)
                        {
                            clusterTimestamp = (long)ReadUnsigned(fs, (int)elemSize);
                        }
                        else if (elemId == IdSimpleBlock)
                        {
                            TryReadMatchingBlock(fs, elemSize, peekBuf, trackNumber, clusterTimestamp, timecodeScaleNs, out RawCue? cue);
                            if (cue.HasValue)
                            {
                                cues.Add(cue.Value);
                            }
                        }
                        else if (elemId == IdBlockGroup)
                        {
                            long? blockDurationScaled = null;
                            RawCue? pendingCue = null;
                            while (fs.Position < elemEnd - 1)
                            {
                                if (!TryReadEbmlIdAndSize(fs, out int bgId, out long bgSize) || bgSize < 0)
                                {
                                    break;
                                }

                                long bgStart = fs.Position;
                                long bgEnd = Math.Min(elemEnd, bgStart + bgSize);
                                if (bgId == IdBlock)
                                {
                                    TryReadMatchingBlock(fs, bgSize, peekBuf, trackNumber, clusterTimestamp, timecodeScaleNs, out pendingCue);
                                }
                                else if (bgId == IdBlockDuration && pendingCue.HasValue)
                                {
                                    blockDurationScaled = (long)ReadUnsigned(fs, (int)bgSize);
                                }
                                fs.Seek(bgEnd, SeekOrigin.Begin);
                            }

                            if (pendingCue.HasValue)
                            {
                                long? durMs = blockDurationScaled.HasValue
                                    ? (blockDurationScaled.Value * timecodeScaleNs) / 1_000_000L
                                    : null;
                                cues.Add(new RawCue(pendingCue.Value.StartMs, durMs, pendingCue.Value.Text));
                            }
                        }

                        fs.Seek(elemEnd, SeekOrigin.Begin);
                    }

                    if (childSize < 0) break;
                    fs.Seek(childEnd, SeekOrigin.Begin);
                }
            }, ct).ConfigureAwait(false);

            if (cues.Count == 0)
            {
                return false;
            }

            cues.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
            string content = safeFormat == "srt"
                ? FormatSrt(cues)
                : FormatAssOrSsa(cues, codecPrivate);

            byte[] utf8 = Encoding.UTF8.GetBytes(content);
            if (utf8.Length == 0 || utf8.Length > MaxSubtitleOutputBytes)
            {
                return false;
            }

            await File.WriteAllBytesAsync(tmpPath, utf8, ct).ConfigureAwait(false);
            File.Move(tmpPath, outputPath, overwrite: true);
            return true;
        }
        catch
        {
            TryDeleteQuietly(tmpPath);
            throw;
        }
    }

    private static long ParseHeader(Stream fs, out long timecodeScaleNs, List<MkvSubtitleTrackHeader> subtitleTracks)
    {
        timecodeScaleNs = 1_000_000L;
        long fileLen = fs.Length;
        int steps = 0;

        while (fs.Position < fileLen - 4 && steps++ < 64)
        {
            if (!TryReadEbmlIdAndSize(fs, out int elemId, out long elemSize))
            {
                break;
            }

            if (elemId == IdSegment)
            {
                long segDataStart = fs.Position;
                long segEnd = elemSize >= 0 ? Math.Min(fileLen, segDataStart + elemSize) : fileLen;
                int segChildren = 0;
                while (fs.Position < segEnd - 2 && segChildren++ < 128)
                {
                    if (!TryReadEbmlIdAndSize(fs, out int childId, out long childSize))
                    {
                        break;
                    }

                    if (childId == IdCluster || childSize < 0)
                    {
                        break;
                    }

                    long childStart = fs.Position;
                    long childEnd = Math.Min(segEnd, childStart + childSize);

                    if (childId == IdInfo && childSize <= 1024 * 1024)
                    {
                        while (fs.Position < childEnd - 1)
                        {
                            if (!TryReadEbmlIdAndSize(fs, out int infoId, out long infoSize) || infoSize < 0) break;
                            long nextInfo = Math.Min(childEnd, fs.Position + infoSize);
                            if (infoId == IdTimecodeScale)
                            {
                                long parsed = (long)ReadUnsigned(fs, (int)infoSize);
                                if (parsed > 0) timecodeScaleNs = parsed;
                            }
                            fs.Seek(nextInfo, SeekOrigin.Begin);
                        }
                    }
                    else if (childId == IdTracks && childSize <= 4 * 1024 * 1024)
                    {
                        ParseTracksElement(fs, childEnd, subtitleTracks);
                    }

                    fs.Seek(childEnd, SeekOrigin.Begin);
                }

                return segDataStart;
            }

            if (elemSize < 0) break;
            fs.Seek(Math.Min(fileLen, fs.Position + elemSize), SeekOrigin.Begin);
        }

        return -1;
    }

    private static void ParseTracksElement(Stream fs, long tracksEnd, List<MkvSubtitleTrackHeader> output)
    {
        while (fs.Position < tracksEnd - 1)
        {
            if (!TryReadEbmlIdAndSize(fs, out int elemId, out long elemSize) || elemSize < 0)
            {
                break;
            }

            long elemEnd = Math.Min(tracksEnd, fs.Position + elemSize);
            if (elemId == IdTrackEntry)
            {
                int trackNum = 0;
                int trackType = 0;
                string codecId = string.Empty;
                string lang = string.Empty;
                string name = string.Empty;
                bool isDefault = false;
                bool isForced = false;
                byte[]? codecPrivate = null;

                while (fs.Position < elemEnd - 1)
                {
                    if (!TryReadEbmlIdAndSize(fs, out int teId, out long teSize) || teSize < 0) break;
                    long teEnd = Math.Min(elemEnd, fs.Position + teSize);
                    switch (teId)
                    {
                        case IdTrackNumber:
                            trackNum = (int)ReadUnsigned(fs, (int)teSize);
                            break;
                        case IdTrackType:
                            trackType = (int)ReadUnsigned(fs, (int)teSize);
                            break;
                        case IdCodecId:
                            codecId = ReadAsciiString(fs, (int)teSize);
                            break;
                        case IdLanguage:
                            lang = ReadAsciiString(fs, (int)teSize);
                            break;
                        case IdLanguageIetf:
                            if (string.IsNullOrEmpty(lang)) lang = ReadAsciiString(fs, (int)teSize);
                            break;
                        case IdName:
                            name = ReadUtf8String(fs, (int)teSize);
                            break;
                        case IdFlagDefault:
                            isDefault = ReadUnsigned(fs, (int)teSize) == 1;
                            break;
                        case IdFlagForced:
                            isForced = ReadUnsigned(fs, (int)teSize) == 1;
                            break;
                        case IdCodecPrivate:
                            if (teSize is > 0 and <= 512 * 1024)
                            {
                                codecPrivate = new byte[(int)teSize];
                                ReadExact(fs, codecPrivate);
                            }
                            break;
                    }
                    fs.Seek(teEnd, SeekOrigin.Begin);
                }

                if (trackType == 0x11 && trackNum > 0)
                {
                    string? fmt = MapCodecIdToFormat(codecId);
                    if (fmt != null)
                    {
                        output.Add(new MkvSubtitleTrackHeader(trackNum, codecId, fmt, lang, name, isDefault, isForced, codecPrivate));
                    }
                }
            }

            fs.Seek(elemEnd, SeekOrigin.Begin);
        }
    }

    private static void TryReadMatchingBlock(
        Stream fs,
        long blockSize,
        Span<byte> peekBuf,
        int targetTrackNumber,
        long clusterTimestamp,
        long timecodeScaleNs,
        out RawCue? cue)
    {
        cue = null;
        if (blockSize < 4)
        {
            return;
        }

        int headRead = (int)Math.Min(11, blockSize);
        int actual = fs.Read(peekBuf[..headRead]);
        if (actual < 4)
        {
            return;
        }

        int first = peekBuf[0];
        int vintLen = GetVintLength(first);
        if (vintLen <= 0 || vintLen + 3 > actual)
        {
            return;
        }

        long trackNum = first & ((1 << (8 - vintLen)) - 1);
        for (int i = 1; i < vintLen; i++)
        {
            trackNum = (trackNum << 8) | peekBuf[i];
        }

        if (trackNum != targetTrackNumber)
        {
            // Fast path: video/audio block — caller immediately seeks to elemEnd!
            return;
        }

        short relTs = (short)((peekBuf[vintLen] << 8) | peekBuf[vintLen + 1]);
        byte flags = peekBuf[vintLen + 2];
        int lacing = (flags >> 1) & 0x03;
        if (lacing != 0)
        {
            // Laced subtitle blocks are non-standard; skip cleanly rather than corrupting text.
            return;
        }

        long headerBytes = vintLen + 3;
        long payloadBytes = blockSize - headerBytes;
        if (payloadBytes <= 0 || payloadBytes > 256 * 1024)
        {
            return;
        }

        // Rewind to end of block header because peekBuf may have read past headerBytes.
        long extraRead = actual - headerBytes;
        if (extraRead > 0)
        {
            fs.Seek(-extraRead, SeekOrigin.Current);
        }

        byte[] payload = new byte[(int)payloadBytes];
        ReadExact(fs, payload);
        string text = Encoding.UTF8.GetString(payload).TrimEnd('\0');
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        long startMs = Math.Max(0, ((clusterTimestamp + relTs) * timecodeScaleNs) / 1_000_000L);
        cue = new RawCue(startMs, null, text);
    }

    private static string FormatSrt(List<RawCue> cues)
    {
        var sb = new StringBuilder(cues.Count * 64);
        int idx = 1;
        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            long fallbackEnd = (i + 1 < cues.Count && cues[i + 1].StartMs > c.StartMs)
                ? Math.Min(cues[i + 1].StartMs, c.StartMs + 3000)
                : c.StartMs + 2500;
            long endMs = c.DurationMs.HasValue && c.DurationMs.Value > 0
                ? c.StartMs + c.DurationMs.Value
                : Math.Max(c.StartMs + 500, fallbackEnd);

            sb.Append(idx++).Append("\r\n");
            sb.Append(FormatSrtTime(c.StartMs)).Append(" --> ").Append(FormatSrtTime(endMs)).Append("\r\n");
            sb.Append(c.Text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n").Trim()).Append("\r\n\r\n");
        }
        return sb.ToString();
    }

    private static string FormatAssOrSsa(List<RawCue> cues, byte[]? codecPrivate)
    {
        var sb = new StringBuilder(cues.Count * 96 + (codecPrivate?.Length ?? 0));
        if (codecPrivate is { Length: > 0 })
        {
            string header = Encoding.UTF8.GetString(codecPrivate).TrimEnd('\0', '\r', '\n');
            sb.Append(header).Append("\r\n");
            if (!header.Contains("[Events]", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("\r\n[Events]\r\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\r\n");
            }
            else if (!header.Contains("Format: Layer", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\r\n");
            }
        }
        else
        {
            sb.Append("[Script Info]\r\nScriptType: v4.00+\r\n\r\n[Events]\r\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\r\n");
        }

        for (int i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            long fallbackEnd = (i + 1 < cues.Count && cues[i + 1].StartMs > c.StartMs)
                ? Math.Min(cues[i + 1].StartMs, c.StartMs + 3000)
                : c.StartMs + 2500;
            long endMs = c.DurationMs.HasValue && c.DurationMs.Value > 0
                ? c.StartMs + c.DurationMs.Value
                : Math.Max(c.StartMs + 500, fallbackEnd);

            // MKV ASS/SSA block: ReadOrder,Layer,Style,Name,MarginL,MarginR,MarginV,Effect,Text
            string line = c.Text;
            int firstComma = line.IndexOf(',');
            int secondComma = firstComma >= 0 ? line.IndexOf(',', firstComma + 1) : -1;
            if (secondComma >= 0)
            {
                string layer = line[(firstComma + 1)..secondComma];
                string rest = line[(secondComma + 1)..];
                sb.Append("Dialogue: ").Append(layer).Append(',')
                  .Append(FormatAssTime(c.StartMs)).Append(',')
                  .Append(FormatAssTime(endMs)).Append(',')
                  .Append(rest.TrimEnd('\r', '\n')).Append("\r\n");
            }
        }

        return sb.ToString();
    }

    private static string FormatSrtTime(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}");
    }

    private static string FormatAssTime(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        int cs = ts.Milliseconds / 10;
        return string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{cs:00}");
    }

    private static int GetVintLength(int firstByte)
    {
        if ((firstByte & 0x80) != 0) return 1;
        if ((firstByte & 0x40) != 0) return 2;
        if ((firstByte & 0x20) != 0) return 3;
        if ((firstByte & 0x10) != 0) return 4;
        if ((firstByte & 0x08) != 0) return 5;
        if ((firstByte & 0x04) != 0) return 6;
        if ((firstByte & 0x02) != 0) return 7;
        if ((firstByte & 0x01) != 0) return 8;
        return 0;
    }

    private static bool TryReadEbmlIdAndSize(Stream fs, out int id, out long size)
    {
        id = 0;
        size = -1;
        int first = fs.ReadByte();
        if (first < 0) return false;

        int idLen;
        if ((first & 0x80) != 0) idLen = 1;
        else if ((first & 0x40) != 0) idLen = 2;
        else if ((first & 0x20) != 0) idLen = 3;
        else if ((first & 0x10) != 0) idLen = 4;
        else return false;

        int rawId = first;
        for (int i = 1; i < idLen; i++)
        {
            int b = fs.ReadByte();
            if (b < 0) return false;
            rawId = (rawId << 8) | b;
        }
        id = rawId;

        int sFirst = fs.ReadByte();
        if (sFirst < 0) return false;
        int sizeLen = GetVintLength(sFirst);
        if (sizeLen == 0) return false;

        int mask = (1 << (8 - sizeLen)) - 1;
        long sVal = sFirst & mask;
        bool allOnes = sVal == mask;
        for (int i = 1; i < sizeLen; i++)
        {
            int b = fs.ReadByte();
            if (b < 0) return false;
            if (b != 0xFF) allOnes = false;
            sVal = (sVal << 8) | (uint)b;
        }

        size = allOnes ? -1 : sVal;
        return true;
    }

    private static ulong ReadUnsigned(Stream fs, int len)
    {
        ulong val = 0;
        for (int i = 0; i < len; i++)
        {
            int b = fs.ReadByte();
            if (b < 0) break;
            val = (val << 8) | (uint)b;
        }
        return val;
    }

    private static string ReadAsciiString(Stream fs, int len)
    {
        if (len <= 0 || len > 4096) return string.Empty;
        byte[] buf = new byte[len];
        ReadExact(fs, buf);
        return Encoding.ASCII.GetString(buf).TrimEnd('\0');
    }

    private static string ReadUtf8String(Stream fs, int len)
    {
        if (len <= 0 || len > 4096) return string.Empty;
        byte[] buf = new byte[len];
        ReadExact(fs, buf);
        return Encoding.UTF8.GetString(buf).TrimEnd('\0');
    }

    private static void ReadExact(Stream fs, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int r = fs.Read(buffer, total, buffer.Length - total);
            if (r <= 0) break;
            total += r;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
