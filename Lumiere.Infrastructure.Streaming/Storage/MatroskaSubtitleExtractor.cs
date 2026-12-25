using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Microsoft.Win32.SafeHandles;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// Pure-C#, zero-dependency lazy Matroska (MKV) subtitle extractor.
/// Scans only container headers at index time and performs a single-pass RandomAccess scan across
/// all text subtitle tracks (S_TEXT/UTF8 -> srt, S_TEXT/ASS -> ass, S_TEXT/SSA -> ssa), skipping
/// video/audio payloads without Seek/ReadByte thrashing. Bitmap codecs (PGS/VobSub) are skipped.
/// </summary>
public sealed class MatroskaSubtitleExtractor : IEmbeddedSubtitleExtractor
{
    public const int MaxSubtitleOutputBytes = 16 * 1024 * 1024;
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
    private readonly ConcurrentDictionary<string, Task<Dictionary<int, string>>> _inFlightByFile = new(StringComparer.OrdinalIgnoreCase);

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

    public async Task<string?> GetOrExtractSubtitlePathAsync(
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
            return null;
        }

        string safeFormat = format.Trim().TrimStart('.').ToLowerInvariant();
        if (safeFormat is not ("srt" or "ass" or "ssa"))
        {
            return null;
        }

        Directory.CreateDirectory(_cacheDirectory);
        string requestedCachePath = BuildCachePath(virtualMediaId, trackNumber, fileSize, lastModifiedUtc, safeFormat);
        if (File.Exists(requestedCachePath) && new FileInfo(requestedCachePath).Length > 0)
        {
            return requestedCachePath;
        }

        // Deduplicate by media file (not per track) so requesting Track 4 and Track 5 concurrently performs
        // ONE single RandomAccess pass that writes every uncached text subtitle track in the MKV.
        string fileKey = $"{virtualMediaId:N}|{fileSize}|{lastModifiedUtc.UtcTicks}";
        Task<Dictionary<int, string>> sharedTask = _inFlightByFile.GetOrAdd(fileKey, key => Task.Run(async () =>
        {
            try
            {
                var headers = EnumerateTextSubtitleTracks(canonicalMediaPath);
                var targets = new Dictionary<int, (string Format, string OutputPath)>();
                var alreadyCached = new Dictionary<int, string>();

                foreach (var h in headers)
                {
                    string path = BuildCachePath(virtualMediaId, h.TrackNumber, fileSize, lastModifiedUtc, h.OutputFormat);
                    if (File.Exists(path) && new FileInfo(path).Length > 0)
                    {
                        alreadyCached[h.TrackNumber] = path;
                    }
                    else
                    {
                        targets[h.TrackNumber] = (h.OutputFormat, path);
                    }
                }

                if (!targets.ContainsKey(trackNumber) && !alreadyCached.ContainsKey(trackNumber))
                {
                    targets[trackNumber] = (safeFormat, requestedCachePath);
                }

                if (targets.Count > 0)
                {
                    var extracted = await ExtractTracksToFilesAsync(canonicalMediaPath, targets, CancellationToken.None)
                        .ConfigureAwait(false);
                    foreach (var kvp in extracted)
                    {
                        alreadyCached[kvp.Key] = kvp.Value;
                    }
                }

                return alreadyCached;
            }
            finally
            {
                _inFlightByFile.TryRemove(key, out _);
            }
        }));

        var results = await sharedTask.WaitAsync(ct).ConfigureAwait(false);
        return results.TryGetValue(trackNumber, out string? foundPath) && File.Exists(foundPath)
            ? foundPath
            : null;
    }

    private string BuildCachePath(Guid virtualMediaId, int trackNumber, long fileSize, DateTimeOffset lastModifiedUtc, string safeFormat) =>
        Path.Combine(_cacheDirectory, $"{virtualMediaId:N}_{trackNumber}_{fileSize}_{lastModifiedUtc.UtcTicks}.{safeFormat}");

    public static List<MkvSubtitleTrackHeader> EnumerateTextSubtitleTracks(string mkvPath)
    {
        var tracks = new List<MkvSubtitleTrackHeader>();
        if (string.IsNullOrWhiteSpace(mkvPath) || !File.Exists(mkvPath))
        {
            return tracks;
        }

        try
        {
            using var handle = File.OpenHandle(mkvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            long fileLen = RandomAccess.GetLength(handle);
            ParseHeader(handle, fileLen, out _, tracks);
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

        var targets = new Dictionary<int, (string Format, string OutputPath)>
        {
            [trackNumber] = (safeFormat, outputPath)
        };
        var extracted = await ExtractTracksToFilesAsync(mkvPath, targets, ct).ConfigureAwait(false);
        return extracted.ContainsKey(trackNumber);
    }

    public static async Task<Dictionary<int, string>> ExtractTracksToFilesAsync(
        string mkvPath,
        IReadOnlyDictionary<int, (string Format, string OutputPath)> targets,
        CancellationToken ct = default)
    {
        var completed = new Dictionary<int, string>();
        if (targets.Count == 0 || string.IsNullOrWhiteSpace(mkvPath) || !File.Exists(mkvPath))
        {
            return completed;
        }

        var tempFiles = new List<string>(targets.Count);
        try
        {
            long timecodeScaleNs = 1_000_000L;
            var codecPrivates = new Dictionary<int, byte[]?>();
            var cuesByTrack = new Dictionary<int, List<RawCue>>(targets.Count);
            foreach (int tn in targets.Keys)
            {
                cuesByTrack[tn] = new List<RawCue>(512);
            }

            await Task.Run(() =>
            {
                using var handle = File.OpenHandle(mkvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
                long fileLen = RandomAccess.GetLength(handle);
                if (fileLen < 16) return;

                var trackHeaders = new List<MkvSubtitleTrackHeader>();
                long segmentDataStart = ParseHeader(handle, fileLen, out timecodeScaleNs, trackHeaders);
                if (segmentDataStart < 0) return;

                foreach (var t in trackHeaders)
                {
                    if (targets.ContainsKey(t.TrackNumber))
                    {
                        codecPrivates[t.TrackNumber] = t.CodecPrivate;
                    }
                }

                // Single-pass positional RandomAccess walk: one tiny 24B syscall per block header,
                // zero Seek/ReadByte buffer invalidation, extracts all target subtitle tracks together.
                Span<byte> headerBuf = stackalloc byte[24];
                Span<byte> peekBuf = stackalloc byte[16];
                Span<byte> tinyNumBuf = stackalloc byte[16];
                long pos = segmentDataStart;

                while (pos < fileLen - 2)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!TryReadEbmlIdAndSize(handle, ref pos, fileLen, headerBuf, out int childId, out long childSize))
                    {
                        break;
                    }

                    long childEnd = childSize >= 0 ? Math.Min(fileLen, pos + childSize) : fileLen;
                    if (childId != IdCluster)
                    {
                        if (childSize < 0) break;
                        pos = childEnd;
                        continue;
                    }

                    long clusterTimestamp = 0;
                    while (pos < childEnd - 1)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!TryReadEbmlIdAndSize(handle, ref pos, childEnd, headerBuf, out int elemId, out long elemSize) || elemSize < 0)
                        {
                            break;
                        }

                        long elemStart = pos;
                        long elemEnd = Math.Min(childEnd, elemStart + elemSize);

                        if (elemId == IdTimestamp)
                        {
                            clusterTimestamp = (long)ReadUnsigned(handle, elemStart, (int)elemSize, tinyNumBuf);
                        }
                        else if (elemId == IdSimpleBlock)
                        {
                            if (TryReadMatchingBlock(handle, elemStart, elemSize, peekBuf, cuesByTrack.Keys, clusterTimestamp, timecodeScaleNs, out int matchedTrack, out RawCue cue))
                            {
                                cuesByTrack[matchedTrack].Add(cue);
                            }
                        }
                        else if (elemId == IdBlockGroup)
                        {
                            long? blockDurationScaled = null;
                            int pendingTrack = -1;
                            RawCue pendingCue = default;
                            long bgPos = elemStart;

                            while (bgPos < elemEnd - 1)
                            {
                                if (!TryReadEbmlIdAndSize(handle, ref bgPos, elemEnd, headerBuf, out int bgId, out long bgSize) || bgSize < 0)
                                {
                                    break;
                                }

                                long bgStart = bgPos;
                                long bgEnd = Math.Min(elemEnd, bgStart + bgSize);
                                if (bgId == IdBlock)
                                {
                                    if (TryReadMatchingBlock(handle, bgStart, bgSize, peekBuf, cuesByTrack.Keys, clusterTimestamp, timecodeScaleNs, out int matchedTrack, out RawCue cue))
                                    {
                                        pendingTrack = matchedTrack;
                                        pendingCue = cue;
                                    }
                                }
                                else if (bgId == IdBlockDuration && pendingTrack >= 0)
                                {
                                    blockDurationScaled = (long)ReadUnsigned(handle, bgStart, (int)bgSize, tinyNumBuf);
                                }
                                bgPos = bgEnd;
                            }

                            if (pendingTrack >= 0)
                            {
                                long? durMs = blockDurationScaled.HasValue
                                    ? (blockDurationScaled.Value * timecodeScaleNs) / 1_000_000L
                                    : null;
                                cuesByTrack[pendingTrack].Add(new RawCue(pendingCue.StartMs, durMs, pendingCue.Text));
                            }
                        }

                        pos = elemEnd;
                    }

                    if (childSize < 0) break;
                    pos = childEnd;
                }
            }, ct).ConfigureAwait(false);

            foreach (var (tn, (format, outputPath)) in targets)
            {
                if (!cuesByTrack.TryGetValue(tn, out var cues) || cues.Count == 0)
                {
                    continue;
                }

                string? dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                cues.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
                string safeFormat = format.Trim().TrimStart('.').ToLowerInvariant();
                codecPrivates.TryGetValue(tn, out byte[]? codecPrivate);
                string content = safeFormat == "srt"
                    ? FormatSrt(cues)
                    : FormatAssOrSsa(cues, codecPrivate);

                byte[] utf8 = Encoding.UTF8.GetBytes(content);
                if (utf8.Length == 0 || utf8.Length > MaxSubtitleOutputBytes)
                {
                    continue;
                }

                string tmpPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
                tempFiles.Add(tmpPath);
                await File.WriteAllBytesAsync(tmpPath, utf8, ct).ConfigureAwait(false);
                File.Move(tmpPath, outputPath, overwrite: true);
                tempFiles.Remove(tmpPath);
                completed[tn] = outputPath;
            }

            return completed;
        }
        finally
        {
            foreach (string tmp in tempFiles)
            {
                TryDeleteQuietly(tmp);
            }
        }
    }

    private static long ParseHeader(SafeFileHandle handle, long fileLen, out long timecodeScaleNs, List<MkvSubtitleTrackHeader> subtitleTracks)
    {
        timecodeScaleNs = 1_000_000L;
        if (fileLen < 8) return -1;

        Span<byte> headerBuf = stackalloc byte[24];
        Span<byte> tinyNumBuf = stackalloc byte[16];
        long pos = 0;
        int steps = 0;

        while (pos < fileLen - 4 && steps++ < 64)
        {
            if (!TryReadEbmlIdAndSize(handle, ref pos, fileLen, headerBuf, out int elemId, out long elemSize))
            {
                break;
            }

            if (elemId == IdSegment)
            {
                long segDataStart = pos;
                long segEnd = elemSize >= 0 ? Math.Min(fileLen, segDataStart + elemSize) : fileLen;
                int segChildren = 0;
                long childPos = segDataStart;

                while (childPos < segEnd - 2 && segChildren++ < 128)
                {
                    if (!TryReadEbmlIdAndSize(handle, ref childPos, segEnd, headerBuf, out int childId, out long childSize))
                    {
                        break;
                    }

                    if (childId == IdCluster || childSize < 0)
                    {
                        break;
                    }

                    long childStart = childPos;
                    long childEnd = Math.Min(segEnd, childStart + childSize);

                    if (childId == IdInfo && childSize <= 1024 * 1024)
                    {
                        long infoPos = childStart;
                        while (infoPos < childEnd - 1)
                        {
                            if (!TryReadEbmlIdAndSize(handle, ref infoPos, childEnd, headerBuf, out int infoId, out long infoSize) || infoSize < 0)
                            {
                                break;
                            }
                            long infoStart = infoPos;
                            if (infoId == IdTimecodeScale)
                            {
                                long parsed = (long)ReadUnsigned(handle, infoStart, (int)infoSize, tinyNumBuf);
                                if (parsed > 0) timecodeScaleNs = parsed;
                            }
                            infoPos = Math.Min(childEnd, infoStart + infoSize);
                        }
                    }
                    else if (childId == IdTracks && childSize <= 4 * 1024 * 1024)
                    {
                        ParseTracksElement(handle, childStart, childEnd, subtitleTracks);
                    }

                    childPos = childEnd;
                }

                return segDataStart;
            }

            if (elemSize < 0) break;
            pos = Math.Min(fileLen, pos + elemSize);
        }

        return -1;
    }

    private static void ParseTracksElement(SafeFileHandle handle, long tracksStart, long tracksEnd, List<MkvSubtitleTrackHeader> output)
    {
        Span<byte> headerBuf = stackalloc byte[24];
        Span<byte> tinyNumBuf = stackalloc byte[16];
        long pos = tracksStart;

        while (pos < tracksEnd - 1)
        {
            if (!TryReadEbmlIdAndSize(handle, ref pos, tracksEnd, headerBuf, out int elemId, out long elemSize) || elemSize < 0)
            {
                break;
            }

            long elemStart = pos;
            long elemEnd = Math.Min(tracksEnd, elemStart + elemSize);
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
                long tePos = elemStart;

                while (tePos < elemEnd - 1)
                {
                    if (!TryReadEbmlIdAndSize(handle, ref tePos, elemEnd, headerBuf, out int teId, out long teSize) || teSize < 0)
                    {
                        break;
                    }
                    long teStart = tePos;
                    long teEnd = Math.Min(elemEnd, teStart + teSize);
                    switch (teId)
                    {
                        case IdTrackNumber:
                            trackNum = (int)ReadUnsigned(handle, teStart, (int)teSize, tinyNumBuf);
                            break;
                        case IdTrackType:
                            trackType = (int)ReadUnsigned(handle, teStart, (int)teSize, tinyNumBuf);
                            break;
                        case IdCodecId:
                            codecId = ReadAsciiString(handle, teStart, (int)teSize);
                            break;
                        case IdLanguage:
                            lang = ReadAsciiString(handle, teStart, (int)teSize);
                            break;
                        case IdLanguageIetf:
                            if (string.IsNullOrEmpty(lang)) lang = ReadAsciiString(handle, teStart, (int)teSize);
                            break;
                        case IdName:
                            name = ReadUtf8String(handle, teStart, (int)teSize);
                            break;
                        case IdFlagDefault:
                            isDefault = ReadUnsigned(handle, teStart, (int)teSize, tinyNumBuf) == 1;
                            break;
                        case IdFlagForced:
                            isForced = ReadUnsigned(handle, teStart, (int)teSize, tinyNumBuf) == 1;
                            break;
                        case IdCodecPrivate:
                            if (teSize is > 0 and <= 512 * 1024)
                            {
                                codecPrivate = new byte[(int)teSize];
                                ReadExact(handle, teStart, codecPrivate);
                            }
                            break;
                    }
                    tePos = teEnd;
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

            pos = elemEnd;
        }
    }

    private static bool TryReadMatchingBlock(
        SafeFileHandle handle,
        long blockStart,
        long blockSize,
        Span<byte> peekBuf,
        ICollection<int> targetTrackNumbers,
        long clusterTimestamp,
        long timecodeScaleNs,
        out int matchedTrackNumber,
        out RawCue cue)
    {
        matchedTrackNumber = -1;
        cue = default;
        if (blockSize < 4)
        {
            return false;
        }

        int headRead = (int)Math.Min(11, blockSize);
        int actual = RandomAccess.Read(handle, peekBuf[..headRead], blockStart);
        if (actual < 4)
        {
            return false;
        }

        int first = peekBuf[0];
        int vintLen = GetVintLength(first);
        if (vintLen <= 0 || vintLen + 3 > actual)
        {
            return false;
        }

        long trackNum = first & ((1 << (8 - vintLen)) - 1);
        for (int i = 1; i < vintLen; i++)
        {
            trackNum = (trackNum << 8) | peekBuf[i];
        }

        if (trackNum > int.MaxValue || !targetTrackNumbers.Contains((int)trackNum))
        {
            return false;
        }

        short relTs = (short)((peekBuf[vintLen] << 8) | peekBuf[vintLen + 1]);
        byte flags = peekBuf[vintLen + 2];
        int lacing = (flags >> 1) & 0x03;
        if (lacing != 0)
        {
            return false;
        }

        long headerBytes = vintLen + 3;
        long payloadBytes = blockSize - headerBytes;
        if (payloadBytes <= 0 || payloadBytes > 256 * 1024)
        {
            return false;
        }

        byte[] payload = new byte[(int)payloadBytes];
        ReadExact(handle, blockStart + headerBytes, payload);
        string text = Encoding.UTF8.GetString(payload).TrimEnd('\0');
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        long startMs = Math.Max(0, ((clusterTimestamp + relTs) * timecodeScaleNs) / 1_000_000L);
        matchedTrackNumber = (int)trackNum;
        cue = new RawCue(startMs, null, text);
        return true;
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

    private static bool TryReadEbmlIdAndSize(SafeFileHandle handle, ref long pos, long limit, Span<byte> buf, out int id, out long size)
    {
        id = 0;
        size = -1;
        int want = (int)Math.Min(buf.Length, limit - pos);
        if (want < 2) return false;

        int got = RandomAccess.Read(handle, buf[..want], pos);
        if (got < 2) return false;

        int idLen = GetVintLength(buf[0]);
        if (idLen is <= 0 or > 4 || idLen >= got) return false;

        int rawId = buf[0];
        for (int i = 1; i < idLen; i++)
        {
            rawId = (rawId << 8) | buf[i];
        }

        int sFirst = buf[idLen];
        int sizeLen = GetVintLength(sFirst);
        if (sizeLen == 0 || idLen + sizeLen > got) return false;

        int mask = (1 << (8 - sizeLen)) - 1;
        long sVal = sFirst & mask;
        bool allOnes = sVal == mask;
        for (int i = 1; i < sizeLen; i++)
        {
            byte b = buf[idLen + i];
            if (b != 0xFF) allOnes = false;
            sVal = (sVal << 8) | b;
        }

        id = rawId;
        size = allOnes ? -1 : sVal;
        pos += idLen + sizeLen;
        return true;
    }

    private static ulong ReadUnsigned(SafeFileHandle handle, long offset, int len, Span<byte> buf)
    {
        if (len <= 0 || len > buf.Length) return 0;
        int got = RandomAccess.Read(handle, buf[..len], offset);
        ulong val = 0;
        for (int i = 0; i < got; i++)
        {
            val = (val << 8) | buf[i];
        }
        return val;
    }

    private static string ReadAsciiString(SafeFileHandle handle, long offset, int len)
    {
        if (len <= 0 || len > 4096) return string.Empty;
        byte[] buf = new byte[len];
        ReadExact(handle, offset, buf);
        return Encoding.ASCII.GetString(buf).TrimEnd('\0');
    }

    private static string ReadUtf8String(SafeFileHandle handle, long offset, int len)
    {
        if (len <= 0 || len > 4096) return string.Empty;
        byte[] buf = new byte[len];
        ReadExact(handle, offset, buf);
        return Encoding.UTF8.GetString(buf).TrimEnd('\0');
    }

    private static void ReadExact(SafeFileHandle handle, long offset, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int r = RandomAccess.Read(handle, buffer.AsSpan(total), offset + total);
            if (r <= 0) break;
            total += r;
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
