using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LumiereMediaPlayer.Helpers;

public static class ImageBindHelper
{
    public static readonly DependencyProperty SafeUrlProperty = DependencyProperty.RegisterAttached(
        "SafeUrl",
        typeof(string),
        typeof(ImageBindHelper),
        new PropertyMetadata(null, OnSafeUrlChanged));

    public static readonly DependencyProperty DecodeWidthProperty = DependencyProperty.RegisterAttached(
        "DecodeWidth",
        typeof(int),
        typeof(ImageBindHelper),
        new PropertyMetadata(64));

    public static string? GetSafeUrl(DependencyObject obj) => (string?)obj.GetValue(SafeUrlProperty);
    public static void SetSafeUrl(DependencyObject obj, string? value) => obj.SetValue(SafeUrlProperty, value);

    public static int GetDecodeWidth(DependencyObject obj) => (int)obj.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(DependencyObject obj, int value) => obj.SetValue(DecodeWidthProperty, value);

    private static void OnSafeUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Image img)
        {
            int decodeWidth = GetDecodeWidth(img);
            img.Source = SafeImageFromUrl(e.NewValue as string, decodeWidth);
        }
    }

    private static readonly object _cacheLock = new();
    private static readonly Dictionary<string, WeakReference<BitmapImage>> _weakCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> _lruKeys = new();
    private static readonly Dictionary<string, BitmapImage> _strongCache = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxStrongCacheCount = 20;

    public static ImageSource? SafeImageFromUrl(string? url) => SafeImageFromUrl(url, 360);

    public static ImageSource? SafeImageFromUrl(string? url, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        string cacheKey = $"{url}_{decodeWidth}";

        lock (_cacheLock)
        {
            if (_weakCache.Count > 150)
            {
                var deadKeys = new List<string>();
                foreach (var (k, wr) in _weakCache)
                {
                    if (!wr.TryGetTarget(out _)) deadKeys.Add(k);
                }
                foreach (var k in deadKeys) _weakCache.Remove(k);
            }

            // 1. Check strong cache
            if (_strongCache.TryGetValue(cacheKey, out var strongBmp))
            {
                _lruKeys.Remove(cacheKey);
                _lruKeys.AddFirst(cacheKey);
                return strongBmp;
            }

            // 2. Check weak cache
            if (_weakCache.TryGetValue(cacheKey, out var weakRef) && weakRef.TryGetTarget(out var cachedBmp))
            {
                PromoteToStrong(cacheKey, cachedBmp);
                return cachedBmp;
            }
        }

        try
        {
            var bmp = new BitmapImage();
            int effectiveDecodeWidth = decodeWidth > 0 ? Math.Min(decodeWidth, 1280) : 640;
            bmp.DecodePixelWidth = effectiveDecodeWidth;
            bmp.DecodePixelType = DecodePixelType.Physical;

            Uri? targetUri = null;

            // Direct web or package/appdata URI
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("ms-appx:///", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("ms-appdata:///", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                targetUri = new Uri(url);
            }
            else if (File.Exists(url))
            {
                targetUri = new Uri(Path.GetFullPath(url));
            }
            else if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                targetUri = uri;
            }

            if (targetUri != null)
            {
                bmp.UriSource = targetUri;

                lock (_cacheLock)
                {
                    _weakCache[cacheKey] = new WeakReference<BitmapImage>(bmp);
                    PromoteToStrong(cacheKey, bmp);
                }

                return bmp;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static void PromoteToStrong(string cacheKey, BitmapImage bmp)
    {
        if (_strongCache.ContainsKey(cacheKey))
        {
            _lruKeys.Remove(cacheKey);
        }
        else if (_strongCache.Count >= MaxStrongCacheCount)
        {
            var oldestKey = _lruKeys.Last?.Value;
            if (oldestKey != null)
            {
                _lruKeys.RemoveLast();
                _strongCache.Remove(oldestKey);
            }
        }

        _lruKeys.AddFirst(cacheKey);
        _strongCache[cacheKey] = bmp;
    }

    public static void ClearCache()
    {
        lock (_cacheLock)
        {
            _strongCache.Clear();
            _lruKeys.Clear();
            _weakCache.Clear();
        }
    }

    public static (int StrongCount, int WeakCount) GetCacheStats()
    {
        lock (_cacheLock)
        {
            return (_strongCache.Count, _weakCache.Count);
        }
    }

    public static void TrimCaches() => TrimCaches(MemoryTrimTier.Normal);

    public static Services.Diagnostics.MemorySubsystemStats GetMemoryStats()
    {
        lock (_cacheLock)
        {
            int strong = _strongCache.Count;
            int weak = _weakCache.Count;
            long estBytes = strong * 260_000L; // conservative decoded thumbnail estimate
            return new Services.Diagnostics.MemorySubsystemStats(
                "ImageBindCache",
                estBytes,
                strong,
                $"strong={strong}, weak={weak}");
        }
    }

    public static void TrimCaches(MemoryTrimTier tier)
    {
        lock (_cacheLock)
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                _strongCache.Clear();
                _lruKeys.Clear();
            }
            else if (tier == MemoryTrimTier.Normal)
            {
                int targetCount = MaxStrongCacheCount / 2;
                while (_strongCache.Count > targetCount && _lruKeys.Last != null)
                {
                    var oldestKey = _lruKeys.Last.Value;
                    _lruKeys.RemoveLast();
                    _strongCache.Remove(oldestKey);
                }
            }

            if (tier >= MemoryTrimTier.Light || _weakCache.Count > 100)
            {
                var deadKeys = new List<string>();
                foreach (var (k, wr) in _weakCache)
                {
                    if (!wr.TryGetTarget(out _)) deadKeys.Add(k);
                }
                foreach (var k in deadKeys)
                {
                    _weakCache.Remove(k);
                }
            }
        }
    }
}
