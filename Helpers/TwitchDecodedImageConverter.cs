using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Lightweight UI-thread converter that decodes Twitch thumbnails and avatars to target pixel bounds
/// via <see cref="BitmapImage.DecodePixelWidth"/> / <see cref="BitmapImage.DecodePixelHeight"/>,
/// avoiding oversized GPU texture allocations on dense grids.
/// </summary>
public sealed class TwitchDecodedImageConverter : IValueConverter, IDisposable
{
    private static TwitchDecodedImageConverter? s_sharedYouTube;
    private static TwitchDecodedImageConverter? s_sharedTwitch;

    public static TwitchDecodedImageConverter SharedYouTube => s_sharedYouTube ??= new("YouTubeImageCache");
    public static TwitchDecodedImageConverter SharedTwitch => s_sharedTwitch ??= new("TwitchImageCache");
    public static bool IsYouTubeInitialized => s_sharedYouTube != null;
    public static bool IsTwitchInitialized => s_sharedTwitch != null;

    private const int MaxEntries = 256;
    private const int EvictBatchSize = 64;
    private readonly Dictionary<string, (BitmapImage Image, long EstimatedBytes, LinkedListNode<string> Node)> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _lruOrder = new();
    private readonly IDisposable _trimToken;
    private long _estimatedBytes;
    private bool _disposed;

    public TwitchDecodedImageConverter() : this("TwitchDecodedImageConverter") { }

    private TwitchDecodedImageConverter(string tag)
    {
        _trimToken = MemoryTrimHelper.RegisterTrimAction(tag, tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                App.DispatchToMainUiThread(ClearCache);
            }
            else if (tier == MemoryTrimTier.Normal)
            {
                App.DispatchToMainUiThread(() => TrimTo(MaxEntries / 2));
            }
        });
    }

    public int CacheCount => _cache.Count;
    public long EstimatedBytes => _estimatedBytes;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _trimToken.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        ClearCache();
    }

    public void TrimTo(int maxEntries)
    {
        int target = Math.Max(0, maxEntries);
        while (_cache.Count > target && _lruOrder.Last != null)
        {
            LinkedListNode<string> tail = _lruOrder.Last;
            _lruOrder.RemoveLast();
            if (_cache.Remove(tail.Value, out var removed))
            {
                _estimatedBytes = Math.Max(0L, _estimatedBytes - removed.EstimatedBytes);
            }
        }
    }

    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        (int width, int height) = ParseDimensions(parameter as string);
        return GetOrCreate(url, width, height);
    }

    public BitmapImage? GetOrCreate(string? url, int width, int height = 0)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        int clampedW = width > 0 ? Math.Min(width, 1920) : 0;
        int clampedH = height > 0 ? Math.Min(height, 1920) : 0;
        string cacheKey = $"{clampedW}x{clampedH}|{url}";
        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            _lruOrder.Remove(cached.Node);
            _lruOrder.AddFirst(cached.Node);
            return cached.Image;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (_cache.Count >= MaxEntries)
        {
            for (int i = 0; i < EvictBatchSize && _lruOrder.Last != null; i++)
            {
                LinkedListNode<string> tail = _lruOrder.Last;
                _lruOrder.RemoveLast();
                if (_cache.Remove(tail.Value, out var evicted))
                {
                    _estimatedBytes = Math.Max(0L, _estimatedBytes - evicted.EstimatedBytes);
                }
            }
        }

        var bmp = new BitmapImage(uri);
        if (clampedW > 0) bmp.DecodePixelWidth = clampedW;
        if (clampedH > 0) bmp.DecodePixelHeight = clampedH;
        // DecodePixelType.Physical prevents 2.25x–4x HiDPI upscaling bloat when callers pass target pixel caps.
        if (clampedW > 0 || clampedH > 0) bmp.DecodePixelType = DecodePixelType.Physical;

        int estW = clampedW > 0 ? clampedW : (clampedH > 0 ? clampedH * 16 / 9 : 480);
        int estH = clampedH > 0 ? clampedH : Math.Max(1, estW * 9 / 16);
        long entryBytes = (long)estW * estH * 4L;
        LinkedListNode<string> node = _lruOrder.AddFirst(cacheKey);
        _cache[cacheKey] = (bmp, entryBytes, node);
        _estimatedBytes += entryBytes;
        return bmp;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();

    public void ClearCache()
    {
        _cache.Clear();
        _lruOrder.Clear();
        _estimatedBytes = 0;
    }

    private static (int Width, int Height) ParseDimensions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (0, 0);
        }

        int sep = raw.IndexOf('x', StringComparison.OrdinalIgnoreCase);
        if (sep < 0)
        {
            return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int single)
                ? (single, 0)
                : (0, 0);
        }

        int.TryParse(raw.AsSpan(0, sep).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int w);
        int.TryParse(raw.AsSpan(sep + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int h);
        return (Math.Max(0, w), Math.Max(0, h));
    }
}

/// <summary>
/// XAML-instantiable converter forwarding all YouTube panels through the single shared
/// <see cref="TwitchDecodedImageConverter.SharedYouTube"/> bounded LRU cache.
/// </summary>
public sealed class YouTubeSharedImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language) =>
        TwitchDecodedImageConverter.SharedYouTube.Convert(value, targetType, parameter, language);

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>
/// XAML-instantiable converter forwarding Twitch views/panels through the single shared
/// <see cref="TwitchDecodedImageConverter.SharedTwitch"/> bounded LRU cache (avoids per-page trim token leaks).
/// </summary>
public sealed class TwitchSharedImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language) =>
        TwitchDecodedImageConverter.SharedTwitch.Convert(value, targetType, parameter, language);

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
