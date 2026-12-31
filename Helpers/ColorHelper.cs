using System;
using System.Collections.Generic;
using Windows.UI;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

public static class ColorHelper
{
    private const int MaxBrushCacheCount = 128;
    private static readonly Dictionary<string, (SolidColorBrush Brush, LinkedListNode<string> Node)> _brushCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> _lru = new();
    private static readonly object _brushLock = new();
    private static readonly IDisposable _trimToken = MemoryTrimHelper.RegisterTrimAction(
        "ColorHelper.BrushCache",
        tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                ClearCache();
            }
            else if (tier == MemoryTrimTier.Normal)
            {
                TrimTo(MaxBrushCacheCount / 2);
            }
        });

    public static Color FromHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return Color.FromArgb(255, 0, 120, 212);
        hex = hex.TrimStart('#');

        if (hex.Length == 6)
        {
            return Color.FromArgb(
                255,
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16));
        }

        if (hex.Length == 8)
        {
            return Color.FromArgb(
                Convert.ToByte(hex[..2], 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16),
                Convert.ToByte(hex.Substring(6, 2), 16));
        }

        return Color.FromArgb(255, 0, 120, 212);
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Brush BrushFromHex(string? hex) => BrushFromHex(hex, "#0078D4");

    public static Brush BrushFromHex(string? hex, string defaultHex)
    {
        string key = string.IsNullOrWhiteSpace(hex) ? defaultHex : hex;
        lock (_brushLock)
        {
            _ = _trimToken;
            if (_brushCache.TryGetValue(key, out var cached))
            {
                _lru.Remove(cached.Node);
                _lru.AddFirst(cached.Node);
                return cached.Brush;
            }

            if (_brushCache.Count >= MaxBrushCacheCount && _lru.Last != null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _brushCache.Remove(tail.Value);
            }

            var color = FromHex(key);
            var brush = new SolidColorBrush(color);
            var node = _lru.AddFirst(key);
            _brushCache[key] = (brush, node);
            return brush;
        }
    }

    public static int CacheCount
    {
        get { lock (_brushLock) { return _brushCache.Count; } }
    }

    public static void TrimTo(int maxEntries)
    {
        lock (_brushLock)
        {
            int target = Math.Max(0, maxEntries);
            while (_brushCache.Count > target && _lru.Last != null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _brushCache.Remove(tail.Value);
            }
        }
    }

    public static void ClearCache()
    {
        lock (_brushLock)
        {
            _brushCache.Clear();
            _lru.Clear();
        }
    }
}
