using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Lumiere.Application.Streaming.Viewer;

/// <summary>
/// Pure-C# subtitle timestamp shifter for seeked Variable/Hybrid streams where the host transcoder
/// resets fragment timestamps to 00:00:00 relative to the requested seek offset.
/// Keeps the original cached subtitle bytes intact so repeated seeks or switches back to Direct never drift.
/// </summary>
public static partial class SubtitleTimestampShifter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static byte[] ShiftIfNeeded(byte[] sourceBytes, string? format, double offsetSeconds)
    {
        if (sourceBytes == null || sourceBytes.Length == 0 || offsetSeconds <= 0.01)
        {
            return sourceBytes ?? Array.Empty<byte>();
        }

        string ext = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        long offsetMs = (long)Math.Round(offsetSeconds * 1000.0);
        if (offsetMs <= 10)
        {
            return sourceBytes;
        }

        string text = DecodeUtf8StripBom(sourceBytes);
        string shifted = ext switch
        {
            "srt" => ShiftSrt(text, offsetMs),
            "vtt" => ShiftVtt(text, offsetMs),
            "ass" or "ssa" => ShiftAssOrSsa(text, offsetMs),
            _ => text
        };

        return Utf8NoBom.GetBytes(shifted);
    }

    private static string DecodeUtf8StripBom(byte[] bytes)
    {
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
    }

    private static string ShiftSrt(string text, long offsetMs)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] blocks = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder(text.Length);
        int outIndex = 1;

        foreach (string rawBlock in blocks)
        {
            string[] lines = rawBlock.Split('\n');
            int arrowLineIdx = -1;
            for (int i = 0; i < Math.Min(lines.Length, 3); i++)
            {
                if (lines[i].Contains("-->", StringComparison.Ordinal))
                {
                    arrowLineIdx = i;
                    break;
                }
            }

            if (arrowLineIdx < 0) continue;

            var match = SrtVttArrowRegex().Match(lines[arrowLineIdx]);
            if (!match.Success) continue;

            if (!TryParseSrtVttTimestamp(match.Groups[1].Value, out long startMs) ||
                !TryParseSrtVttTimestamp(match.Groups[2].Value, out long endMs))
            {
                continue;
            }

            if (endMs <= offsetMs)
            {
                continue;
            }

            long newStart = Math.Max(0, startMs - offsetMs);
            long newEnd = Math.Max(newStart + 50, endMs - offsetMs);

            sb.Append(outIndex++).Append("\r\n");
            sb.Append(FormatSrtTimestamp(newStart)).Append(" --> ").Append(FormatSrtTimestamp(newEnd)).Append("\r\n");
            for (int i = arrowLineIdx + 1; i < lines.Length; i++)
            {
                sb.Append(lines[i]).Append("\r\n");
            }
            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    private static string ShiftVtt(string text, long offsetMs)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] blocks = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder(text.Length);
        bool wroteHeader = false;

        foreach (string rawBlock in blocks)
        {
            if (rawBlock.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(rawBlock.Replace("\n", "\r\n")).Append("\r\n\r\n");
                wroteHeader = true;
                continue;
            }

            if (!wroteHeader)
            {
                sb.Append("WEBVTT\r\n\r\n");
                wroteHeader = true;
            }

            string[] lines = rawBlock.Split('\n');
            int arrowLineIdx = -1;
            for (int i = 0; i < Math.Min(lines.Length, 3); i++)
            {
                if (lines[i].Contains("-->", StringComparison.Ordinal))
                {
                    arrowLineIdx = i;
                    break;
                }
            }

            if (arrowLineIdx < 0)
            {
                // Preserve NOTE / STYLE / REGION blocks cleanly.
                if (lines[0].StartsWith("NOTE", StringComparison.OrdinalIgnoreCase) ||
                    lines[0].StartsWith("STYLE", StringComparison.OrdinalIgnoreCase) ||
                    lines[0].StartsWith("REGION", StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append(rawBlock.Replace("\n", "\r\n")).Append("\r\n\r\n");
                }
                continue;
            }

            var match = SrtVttArrowRegex().Match(lines[arrowLineIdx]);
            if (!match.Success) continue;

            if (!TryParseSrtVttTimestamp(match.Groups[1].Value, out long startMs) ||
                !TryParseSrtVttTimestamp(match.Groups[2].Value, out long endMs))
            {
                continue;
            }

            if (endMs <= offsetMs)
            {
                continue;
            }

            long newStart = Math.Max(0, startMs - offsetMs);
            long newEnd = Math.Max(newStart + 50, endMs - offsetMs);
            string cueSettings = match.Groups[3].Value;

            if (arrowLineIdx > 0)
            {
                for (int i = 0; i < arrowLineIdx; i++)
                {
                    sb.Append(lines[i]).Append("\r\n");
                }
            }

            sb.Append(FormatVttTimestamp(newStart)).Append(" --> ").Append(FormatVttTimestamp(newEnd));
            if (!string.IsNullOrEmpty(cueSettings))
            {
                sb.Append(cueSettings);
            }
            sb.Append("\r\n");
            for (int i = arrowLineIdx + 1; i < lines.Length; i++)
            {
                sb.Append(lines[i]).Append("\r\n");
            }
            sb.Append("\r\n");
        }

        if (!wroteHeader)
        {
            return "WEBVTT\r\n\r\n";
        }

        return sb.ToString();
    }

    private static string ShiftAssOrSsa(string text, long offsetMs)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var sb = new StringBuilder(text.Length);

        foreach (string line in lines)
        {
            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(line).Append("\r\n");
                continue;
            }

            // Dialogue: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text
            int c1 = line.IndexOf(',');
            int c2 = c1 >= 0 ? line.IndexOf(',', c1 + 1) : -1;
            int c3 = c2 >= 0 ? line.IndexOf(',', c2 + 1) : -1;
            if (c1 < 0 || c2 < 0 || c3 < 0)
            {
                sb.Append(line).Append("\r\n");
                continue;
            }

            string startStr = line[(c1 + 1)..c2].Trim();
            string endStr = line[(c2 + 1)..c3].Trim();
            if (!TryParseAssTimestamp(startStr, out long startMs) ||
                !TryParseAssTimestamp(endStr, out long endMs))
            {
                sb.Append(line).Append("\r\n");
                continue;
            }

            if (endMs <= offsetMs)
            {
                continue;
            }

            long newStart = Math.Max(0, startMs - offsetMs);
            long newEnd = Math.Max(newStart + 50, endMs - offsetMs);
            sb.Append(line[..(c1 + 1)])
              .Append(FormatAssTimestamp(newStart)).Append(',')
              .Append(FormatAssTimestamp(newEnd))
              .Append(line[c3..])
              .Append("\r\n");
        }

        return sb.ToString();
    }

    private static bool TryParseSrtVttTimestamp(string raw, out long totalMs)
    {
        totalMs = 0;
        var m = SrtVttTimeRegex().Match(raw.Trim());
        if (!m.Success) return false;

        int hours = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        int minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int seconds = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        string frac = m.Groups[4].Value.PadRight(3, '0');
        int millis = int.Parse(frac[..3], CultureInfo.InvariantCulture);
        totalMs = ((hours * 3600L) + (minutes * 60L) + seconds) * 1000L + millis;
        return true;
    }

    private static bool TryParseAssTimestamp(string raw, out long totalMs)
    {
        totalMs = 0;
        var m = AssTimeRegex().Match(raw.Trim());
        if (!m.Success) return false;

        int hours = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int seconds = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        int cs = int.Parse(m.Groups[4].Value.PadRight(2, '0')[..2], CultureInfo.InvariantCulture);
        totalMs = ((hours * 3600L) + (minutes * 60L) + seconds) * 1000L + (cs * 10L);
        return true;
    }

    private static string FormatSrtTimestamp(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}");
    }

    private static string FormatVttTimestamp(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}");
    }

    private static string FormatAssTimestamp(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        int cs = ts.Milliseconds / 10;
        return string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{cs:00}");
    }

    [GeneratedRegex(@"^\s*(\d+:?\d{2}:\d{2}[,.]\d{1,3})\s*-->\s*(\d+:?\d{2}:\d{2}[,.]\d{1,3})(.*)$")]
    private static partial Regex SrtVttArrowRegex();

    [GeneratedRegex(@"^(?:(\d+):)?(\d{2}):(\d{2})[,.](\d{1,3})$")]
    private static partial Regex SrtVttTimeRegex();

    [GeneratedRegex(@"^(\d+):(\d{2}):(\d{2})\.(\d{1,2})$")]
    private static partial Regex AssTimeRegex();
}
