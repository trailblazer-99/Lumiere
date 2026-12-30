using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Storage.Streams;
using Windows.UI;

namespace LumiereMediaPlayer.Services.Display;

/// <summary>
/// Renders a lightweight Win2D GPU mirror of scrolling media-card pages (rounded cards,
/// LRU-cached poster CanvasBitmaps, text lines, and buttons) directly into a pooled
/// CanvasRenderTarget in sub-millisecond time — completely eliminating RenderTargetBitmap
/// rasterization during scrolling while feeding the exact same Lumen.cso / LumenCluster.cso shaders.
/// </summary>
public sealed class LumenUiSceneCompositor : IDisposable
{
    private const double MaxTargetWidth = 1920.0;
    private const int MaxThumbnailDim = 384;
    private const int MaxCachedTextLayouts = 256;
    private const long FailedKeyCooldownMs = 30_000L;

    private static HttpClient ResolveArtworkClient() =>
        Services.Networking.SharedHttpClients.Resolve("LumiereLumenArtwork", TimeSpan.FromSeconds(8));

    private sealed class CachedBitmapEntry : IDisposable
    {
        public required CanvasBitmap Bitmap { get; init; }
        public required long EstimatedBytes { get; init; }
        public long LastUsedTick { get; set; }
        public void Dispose()
        {
            try { Bitmap.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private readonly Dictionary<string, CachedBitmapEntry> _bitmapCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlightLoads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _failedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<(int FontTenths, bool SemiBold), CanvasTextFormat> _textFormats = new();
    private readonly Dictionary<(string Text, int FontTenths, bool SemiBold, int MaxWidthPx, bool Center), CanvasTextLayout> _textLayouts = new();
    private readonly object _asyncLock = new();

    private CanvasRenderTarget? _target;
    private CanvasDevice? _targetDevice;
    private CanvasImageBrush? _imageBrush;
    private CanvasDevice? _imageBrushDevice;
    private DispatcherQueue? _dispatcherQueue;
    private Rect _rectInRoot;
    private long _sceneVersion;
    private long _assetsRevision;
    private long _lastRenderedContentRevision = -1;
    private long _lastRenderedAssetsRevision = -1;
    private double _lastScrollX = double.NaN;
    private double _lastScrollY = double.NaN;
    private double _lastHostX = double.NaN;
    private double _lastHostY = double.NaN;
    private double _lastHostW = double.NaN;
    private double _lastHostH = double.NaN;
    private Rect? _lastMaskRect;
    private long _totalCachedBytes;
    private bool _disposed;

    private int _perfFrameCount;
    private long _perfTotalDrawUs;
    private int _perfCacheHits;
    private int _perfCacheMisses;
    private int _perfLastItemCount;
    private long _perfLastLogTicks;

    public CanvasBitmap? CurrentTarget => _target;
    public Rect RectInRoot => _rectInRoot;
    public long SceneVersion => Volatile.Read(ref _sceneVersion);
    public bool HasTarget => _target != null && _rectInRoot.Width > 1 && _rectInRoot.Height > 1;

    public event Action? AssetLoaded;

    public void AttachDispatcher(DispatcherQueue? dispatcherQueue)
    {
        if (dispatcherQueue != null)
        {
            _dispatcherQueue = dispatcherQueue;
        }
    }

    public bool RenderIfDirty(LumenSceneFrame frame, Rect? maskRectInRoot, bool force = false)
    {
        if (_disposed || frame.HostWidth < 4 || frame.HostHeight < 4)
        {
            return false;
        }

        long assetsRev = Volatile.Read(ref _assetsRevision);
        bool maskChanged = !AreNullableRectsClose(_lastMaskRect, maskRectInRoot);
        bool unchanged = !force &&
                         _target != null &&
                         frame.ContentRevision == _lastRenderedContentRevision &&
                         assetsRev == _lastRenderedAssetsRevision &&
                         Math.Abs(frame.ScrollOffsetX - _lastScrollX) < 0.15 &&
                         Math.Abs(frame.ScrollOffsetY - _lastScrollY) < 0.15 &&
                         Math.Abs(frame.HostOriginX - _lastHostX) < 0.25 &&
                         Math.Abs(frame.HostOriginY - _lastHostY) < 0.25 &&
                         Math.Abs(frame.HostWidth - _lastHostW) < 0.25 &&
                         Math.Abs(frame.HostHeight - _lastHostH) < 0.25 &&
                         !maskChanged;
        if (unchanged)
        {
            return false;
        }

        try
        {
            CanvasDevice device = LumenGraphicsDeviceProvider.GetDevice();
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);

            double scale = frame.HostWidth > MaxTargetWidth ? (MaxTargetWidth / frame.HostWidth) : 1.0;
            int targetW = Math.Max(4, (int)Math.Round(frame.HostWidth * scale));
            int targetH = Math.Max(4, (int)Math.Round(frame.HostHeight * scale));

            if (_target == null ||
                !ReferenceEquals(_targetDevice, device) ||
                _target.SizeInPixels.Width != (uint)targetW ||
                _target.SizeInPixels.Height != (uint)targetH)
            {
                if (!ReferenceEquals(_targetDevice, device))
                {
                    ClearBitmapCache();
                    ClearTextLayouts();
                    DisposeImageBrush();
                }

                try { _target?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _target = new CanvasRenderTarget(
                    device,
                    targetW,
                    targetH,
                    96f,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
                _targetDevice = device;
            }

            long drawStart = Stopwatch.GetTimestamp();
            long nowTick = Environment.TickCount64;
            int drawnItems = 0;

            using (var ds = _target.CreateDrawingSession())
            {
                ds.Transform = Matrix3x2.CreateScale((float)scale, (float)scale);
                ds.Clear(Color.FromArgb(frame.BgA, frame.BgR, frame.BgG, frame.BgB));

                double offsetX = frame.ContentOriginX - frame.ScrollOffsetX;
                double offsetY = frame.ContentOriginY - frame.ScrollOffsetY;
                var items = frame.Items;

                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    double x = item.X + offsetX;
                    double y = item.Y + offsetY;
                    if (!LumenSceneBudgetHelper.IntersectsViewport(x, y, item.Width, item.Height, frame.HostWidth, frame.HostHeight, 24.0))
                    {
                        continue;
                    }

                    drawnItems++;
                    switch (item.Kind)
                    {
                        case LumenScenePrimitiveKind.RoundedCard:
                            DrawRoundedCard(device, ds, item, x, y, nowTick);
                            break;
                        case LumenScenePrimitiveKind.RoundedButton:
                            DrawRoundedButton(ds, item, x, y);
                            break;
                        case LumenScenePrimitiveKind.TextLine:
                            DrawTextLine(ds, item, x, y);
                            break;
                    }
                }

                if (maskRectInRoot is { Width: > 1, Height: > 1 } maskRect)
                {
                    double mx = maskRect.X - frame.HostOriginX;
                    double my = maskRect.Y - frame.HostOriginY;
                    double x0 = Math.Clamp(mx - 2.0, 0.0, frame.HostWidth);
                    double y0 = Math.Clamp(my - 2.0, 0.0, frame.HostHeight);
                    double x1 = Math.Clamp(mx + maskRect.Width + 2.0, x0, frame.HostWidth);
                    double y1 = Math.Clamp(my + maskRect.Height + 2.0, y0, frame.HostHeight);
                    if (x1 > x0 + 0.5 && y1 > y0 + 0.5)
                    {
                        var prevBlend = ds.Blend;
                        ds.Blend = CanvasBlend.Copy;
                        ds.FillRectangle(new Rect(x0, y0, x1 - x0, y1 - y0), Colors.Transparent);
                        ds.Blend = prevBlend;
                    }
                }
            }

            long drawUs = (Stopwatch.GetTimestamp() - drawStart) * 1_000_000L / Stopwatch.Frequency;
            _rectInRoot = new Rect(frame.HostOriginX, frame.HostOriginY, frame.HostWidth, frame.HostHeight);
            _lastRenderedContentRevision = frame.ContentRevision;
            _lastRenderedAssetsRevision = assetsRev;
            _lastScrollX = frame.ScrollOffsetX;
            _lastScrollY = frame.ScrollOffsetY;
            _lastHostX = frame.HostOriginX;
            _lastHostY = frame.HostOriginY;
            _lastHostW = frame.HostWidth;
            _lastHostH = frame.HostHeight;
            _lastMaskRect = maskRectInRoot;
            Interlocked.Increment(ref _sceneVersion);

            _perfFrameCount++;
            _perfTotalDrawUs += drawUs;
            _perfLastItemCount = drawnItems;
            if (_perfLastLogTicks == 0)
            {
                _perfLastLogTicks = nowTick;
            }
            else if (nowTick - _perfLastLogTicks >= 5000 && _perfFrameCount > 0)
            {
                double avgDrawMs = (_perfTotalDrawUs / 1000.0) / _perfFrameCount;
                double vramMb = _totalCachedBytes / (1024.0 * 1024.0);
                LumiereDiagnosticsLogger.Log(
                    $"[LumenPerf.UiScene] frames={_perfFrameCount} avgDrawMs={avgDrawMs:F3} hits={_perfCacheHits} misses={_perfCacheMisses} vramMB={vramMb:F1} items={_perfLastItemCount} size={targetW}x{targetH}");
                _perfFrameCount = 0;
                _perfTotalDrawUs = 0;
                _perfCacheHits = 0;
                _perfCacheMisses = 0;
                _perfLastLogTicks = nowTick;
            }

            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            ResetTarget();
            return false;
        }
    }

    private void DrawRoundedCard(CanvasDevice device, CanvasDrawingSession ds, LumenSceneItem item, double x, double y, long nowTick)
    {
        double imgH = item.ImageHeight > 1.0 ? Math.Min(item.ImageHeight, item.Height) : item.Height;
        var cardRect = new Rect(x, y, item.Width, imgH);
        float radius = (float)Math.Clamp(item.CornerRadius, 0.0, Math.Min(cardRect.Width, cardRect.Height) * 0.5);

        CanvasBitmap? bmp = null;
        if (!string.IsNullOrWhiteSpace(item.ImageKey) && !string.IsNullOrWhiteSpace(item.ImageUriOrPath))
        {
            if (_bitmapCache.TryGetValue(item.ImageKey, out var entry) && ReferenceEquals(entry.Bitmap.Device, device))
            {
                entry.LastUsedTick = nowTick;
                bmp = entry.Bitmap;
                _perfCacheHits++;
            }
            else
            {
                _perfCacheMisses++;
                QueueBitmapLoad(device, item.ImageKey, item.ImageUriOrPath);
            }
        }

        if (bmp != null && bmp.Size.Width > 1 && bmp.Size.Height > 1)
        {
            var crop = LumenSceneBudgetHelper.ComputeUniformToFillCrop(bmp.Size.Width, bmp.Size.Height, cardRect.Width, cardRect.Height);
            float sx = (float)(cardRect.Width / Math.Max(1.0, crop.Width));
            float sy = (float)(cardRect.Height / Math.Max(1.0, crop.Height));
            var brush = GetOrCreateImageBrush(device, ds, bmp);
            brush.SourceRectangle = new Rect(crop.X, crop.Y, crop.Width, crop.Height);
            brush.Transform = Matrix3x2.CreateTranslation((float)-crop.X, (float)-crop.Y) *
                              Matrix3x2.CreateScale(sx, sy) *
                              Matrix3x2.CreateTranslation((float)cardRect.X, (float)cardRect.Y);
            ds.FillRoundedRectangle(cardRect, radius, radius, brush);
        }
        else if (item.FillA > 0)
        {
            ds.FillRoundedRectangle(cardRect, radius, radius, Color.FromArgb(item.FillA, item.FillR, item.FillG, item.FillB));
        }

        if (item.StrokeA > 0)
        {
            ds.DrawRoundedRectangle(cardRect, radius, radius, Color.FromArgb(item.StrokeA, item.StrokeR, item.StrokeG, item.StrokeB), 1.0f);
        }
    }

    private void DrawRoundedButton(CanvasDrawingSession ds, LumenSceneItem item, double x, double y)
    {
        var rect = new Rect(x, y, item.Width, item.Height);
        float radius = (float)Math.Clamp(item.CornerRadius, 0.0, Math.Min(rect.Width, rect.Height) * 0.5);
        if (item.FillA > 0)
        {
            ds.FillRoundedRectangle(rect, radius, radius, Color.FromArgb(item.FillA, item.FillR, item.FillG, item.FillB));
        }
        if (item.StrokeA > 0)
        {
            ds.DrawRoundedRectangle(rect, radius, radius, Color.FromArgb(item.StrokeA, item.StrokeR, item.StrokeG, item.StrokeB), 1.0f);
        }
        if (!string.IsNullOrWhiteSpace(item.Text))
        {
            var layout = GetOrCreateTextLayout(ds.Device, item.Text, item.FontSize, item.IsSemiBold, (float)rect.Width, (float)rect.Height, centerHorizontal: true);
            ds.DrawTextLayout(layout, (float)rect.X, (float)rect.Y, Color.FromArgb(255, 255, 255, 255));
        }
    }

    private void DrawTextLine(CanvasDrawingSession ds, LumenSceneItem item, double x, double y)
    {
        if (string.IsNullOrWhiteSpace(item.Text) || item.FillA == 0)
        {
            return;
        }
        float w = (float)Math.Max(4.0, item.Width);
        float h = (float)Math.Max(10.0, item.Height);
        var layout = GetOrCreateTextLayout(ds.Device, item.Text, item.FontSize, item.IsSemiBold, w, h, centerHorizontal: false);
        ds.DrawTextLayout(layout, (float)x, (float)y, Color.FromArgb(item.FillA, item.FillR, item.FillG, item.FillB));
    }

    private CanvasTextLayout GetOrCreateTextLayout(CanvasDevice device, string text, float fontSize, bool semiBold, float width, float height, bool centerHorizontal)
    {
        int tenths = Math.Clamp((int)Math.Round(fontSize * 10f), 80, 720);
        int widthKey = Math.Max(4, (int)MathF.Round(width));
        var key = (text, tenths, semiBold, widthKey, centerHorizontal);
        if (_textLayouts.TryGetValue(key, out var existing) && ReferenceEquals(existing.Device, device))
        {
            return existing;
        }
        if (_textLayouts.Count >= MaxCachedTextLayouts)
        {
            ClearTextLayouts();
        }
        var fmt = GetTextFormat(fontSize, semiBold, centerHorizontal);
        var layout = new CanvasTextLayout(device, text, fmt, widthKey, Math.Max(10f, height));
        _textLayouts[key] = layout;
        return layout;
    }

    private void ClearTextLayouts()
    {
        foreach (var layout in _textLayouts.Values)
        {
            try { layout.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        _textLayouts.Clear();
    }

    private CanvasImageBrush GetOrCreateImageBrush(CanvasDevice device, CanvasDrawingSession ds, CanvasBitmap bmp)
    {
        if (_imageBrush == null || !ReferenceEquals(_imageBrushDevice, device))
        {
            DisposeImageBrush();
            _imageBrush = new CanvasImageBrush(ds, bmp)
            {
                ExtendX = CanvasEdgeBehavior.Clamp,
                ExtendY = CanvasEdgeBehavior.Clamp,
                Interpolation = CanvasImageInterpolation.Linear
            };
            _imageBrushDevice = device;
        }
        else
        {
            _imageBrush.Image = bmp;
        }
        return _imageBrush;
    }

    private CanvasTextFormat GetTextFormat(float fontSize, bool semiBold, bool centerHorizontal)
    {
        int tenths = Math.Clamp((int)Math.Round(fontSize * 10f), 80, 720);
        int keyTenths = centerHorizontal ? -tenths : tenths;
        var key = (keyTenths, semiBold);
        if (_textFormats.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var fmt = new CanvasTextFormat
        {
            FontFamily = "Segoe UI",
            FontSize = tenths / 10f,
            FontWeight = semiBold
                ? new Windows.UI.Text.FontWeight { Weight = 600 }
                : new Windows.UI.Text.FontWeight { Weight = 400 },
            WordWrapping = CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
            TrimmingSign = CanvasTrimmingSign.Ellipsis,
            HorizontalAlignment = centerHorizontal ? CanvasHorizontalAlignment.Center : CanvasHorizontalAlignment.Left,
            VerticalAlignment = CanvasVerticalAlignment.Center
        };
        _textFormats[key] = fmt;
        return fmt;
    }

    private void QueueBitmapLoad(CanvasDevice device, string key, string uriOrPath)
    {
        if (!LumenSceneBudgetHelper.IsSafeImageSource(uriOrPath))
        {
            return;
        }

        long now = Environment.TickCount64;
        lock (_asyncLock)
        {
            if (_inFlightLoads.Contains(key))
            {
                return;
            }
            if (_failedKeys.TryGetValue(key, out long failedAt) && now - failedAt < FailedKeyCooldownMs)
            {
                return;
            }
            _inFlightLoads.Add(key);
        }

        _ = Task.Run(async () =>
        {
            CanvasBitmap? loaded = null;
            try
            {
                if (Path.IsPathRooted(uriOrPath) && File.Exists(uriOrPath))
                {
                    using var fs = File.OpenRead(uriOrPath);
                    using var ras = fs.AsRandomAccessStream();
                    loaded = await DecodeScaledThumbnailAsync(device, ras);
                }
                else if (Uri.TryCreate(uriOrPath, UriKind.Absolute, out var uri))
                {
                    if (uri.Scheme.Equals(Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase) && File.Exists(uri.LocalPath))
                    {
                        using var fs = File.OpenRead(uri.LocalPath);
                        using var ras = fs.AsRandomAccessStream();
                        loaded = await DecodeScaledThumbnailAsync(device, ras);
                    }
                    else if (uri.Scheme.Equals("ms-appx", StringComparison.OrdinalIgnoreCase))
                    {
                        var file = await Windows.Storage.StorageFile.GetFileFromApplicationUriAsync(uri);
                        using var ras = await file.OpenReadAsync();
                        loaded = await DecodeScaledThumbnailAsync(device, ras);
                    }
                    else if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    {
                        using var resp = await ResolveArtworkClient().GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                        if (resp.IsSuccessStatusCode &&
                            (resp.Content.Headers.ContentLength == null || resp.Content.Headers.ContentLength <= 8 * 1024 * 1024))
                        {
                            using var memStream = new InMemoryRandomAccessStream();
                            using var netStream = await resp.Content.ReadAsStreamAsync();
                            Stream outStream = memStream.AsStreamForWrite();
                            await netStream.CopyToAsync(outStream);
                            await outStream.FlushAsync();
                            if (memStream.Size > 0 && memStream.Size <= 8 * 1024 * 1024)
                            {
                                memStream.Seek(0);
                                loaded = await DecodeScaledThumbnailAsync(device, memStream);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }

            void Commit()
            {
                lock (_asyncLock)
                {
                    _inFlightLoads.Remove(key);
                    if (loaded == null)
                    {
                        _failedKeys[key] = Environment.TickCount64;
                        return;
                    }
                    _failedKeys.Remove(key);
                }

                if (_disposed || !ReferenceEquals(_targetDevice, device))
                {
                    try { loaded.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    return;
                }

                long estBytes = (long)loaded.SizeInPixels.Width * (long)loaded.SizeInPixels.Height * 4L;
                if (_bitmapCache.TryGetValue(key, out var oldEntry))
                {
                    _totalCachedBytes -= oldEntry.EstimatedBytes;
                    oldEntry.Dispose();
                }

                _bitmapCache[key] = new CachedBitmapEntry
                {
                    Bitmap = loaded,
                    EstimatedBytes = Math.Max(0L, estBytes),
                    LastUsedTick = Environment.TickCount64
                };
                _totalCachedBytes += Math.Max(0L, estBytes);
                EvictIfOverBudget();
                Interlocked.Increment(ref _assetsRevision);
                try { AssetLoaded?.Invoke(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }

            if (_dispatcherQueue != null && !_dispatcherQueue.HasThreadAccess)
            {
                if (!_dispatcherQueue.TryEnqueue(Commit))
                {
                    lock (_asyncLock) { _inFlightLoads.Remove(key); }
                    try { loaded?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                }
            }
            else
            {
                Commit();
            }
        });
    }

    private void EvictIfOverBudget()
    {
        if (_totalCachedBytes <= LumenSceneBudgetHelper.DefaultMaxVramBytes)
        {
            return;
        }

        var snapshot = new List<(string Key, long Bytes, long LastUsedTick)>(_bitmapCache.Count);
        foreach (var kv in _bitmapCache)
        {
            snapshot.Add((kv.Key, kv.Value.EstimatedBytes, kv.Value.LastUsedTick));
        }

        var toEvict = LumenSceneBudgetHelper.SelectEvictionKeys(snapshot, LumenSceneBudgetHelper.DefaultMaxVramBytes);
        foreach (string key in toEvict)
        {
            if (_bitmapCache.Remove(key, out var entry))
            {
                _totalCachedBytes = Math.Max(0L, _totalCachedBytes - entry.EstimatedBytes);
                entry.Dispose();
            }
        }
    }

    private static bool AreNullableRectsClose(Rect? a, Rect? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        return Math.Abs(a.Value.X - b.Value.X) < 0.5 &&
               Math.Abs(a.Value.Y - b.Value.Y) < 0.5 &&
               Math.Abs(a.Value.Width - b.Value.Width) < 0.5 &&
               Math.Abs(a.Value.Height - b.Value.Height) < 0.5;
    }

    public void ResetTarget()
    {
        DisposeImageBrush();
        try { _target?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _target = null;
        _targetDevice = null;
        _rectInRoot = default;
        _lastRenderedContentRevision = -1;
        _lastRenderedAssetsRevision = -1;
        _lastScrollX = double.NaN;
        _lastScrollY = double.NaN;
        _lastMaskRect = null;
    }

    private void DisposeImageBrush()
    {
        if (_imageBrush != null)
        {
            try { _imageBrush.Image = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            try { _imageBrush.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _imageBrush = null;
        }
        _imageBrushDevice = null;
    }

    public (long EstimatedBytes, int CachedBitmaps, int TextLayouts) GetMemoryStats()
    {
        long targetBytes = 0;
        if (_target != null)
        {
            targetBytes = (long)_target.SizeInPixels.Width * (long)_target.SizeInPixels.Height * 4L;
        }
        return (_totalCachedBytes + targetBytes, _bitmapCache.Count, _textLayouts.Count);
    }

    public void TrimIdle(MemoryTrimTier tier)
    {
        if (_disposed || tier == MemoryTrimTier.None)
        {
            return;
        }

        if (tier >= MemoryTrimTier.Deep)
        {
            ResetTarget();
            ClearBitmapCache();
            ClearTextLayouts();
            foreach (var fmt in _textFormats.Values)
            {
                try { fmt.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            _textFormats.Clear();
            return;
        }

        if (tier == MemoryTrimTier.Normal)
        {
            ResetTarget();
            ClearTextLayouts();
            // Halve cached bitmap budget when idle/normal trim triggers
            long halfBudget = LumenSceneBudgetHelper.DefaultMaxVramBytes / 2;
            if (_totalCachedBytes > halfBudget)
            {
                var snapshot = new List<(string Key, long Bytes, long LastUsedTick)>(_bitmapCache.Count);
                foreach (var kvp in _bitmapCache)
                {
                    snapshot.Add((kvp.Key, kvp.Value.EstimatedBytes, kvp.Value.LastUsedTick));
                }
                foreach (string key in LumenSceneBudgetHelper.SelectEvictionKeys(snapshot, halfBudget))
                {
                    if (_bitmapCache.Remove(key, out var entry))
                    {
                        _totalCachedBytes = Math.Max(0L, _totalCachedBytes - entry.EstimatedBytes);
                        entry.Dispose();
                    }
                }
            }
        }
    }

    private void ClearBitmapCache()
    {
        foreach (var entry in _bitmapCache.Values)
        {
            entry.Dispose();
        }
        _bitmapCache.Clear();
        _totalCachedBytes = 0;
        lock (_asyncLock)
        {
            _failedKeys.Clear();
        }
    }

    private static async Task<CanvasBitmap?> DecodeScaledThumbnailAsync(CanvasDevice device, IRandomAccessStream stream)
    {
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        uint srcW = decoder.PixelWidth;
        uint srcH = decoder.PixelHeight;
        if (srcW == 0 || srcH == 0)
        {
            return null;
        }
        uint outW = srcW;
        uint outH = srcH;
        if (srcW > MaxThumbnailDim || srcH > MaxThumbnailDim)
        {
            double scale = Math.Min((double)MaxThumbnailDim / srcW, (double)MaxThumbnailDim / srcH);
            outW = Math.Max(4u, (uint)Math.Round(srcW * scale));
            outH = Math.Max(4u, (uint)Math.Round(srcH * scale));
        }
        var transform = new Windows.Graphics.Imaging.BitmapTransform
        {
            ScaledWidth = outW,
            ScaledHeight = outH,
            InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Linear
        };
        var pixelData = await decoder.GetPixelDataAsync(
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            transform,
            Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation,
            Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);
        byte[] pixels = pixelData.DetachPixelData();
        return CanvasBitmap.CreateFromBytes(
            device,
            pixels,
            (int)outW,
            (int)outH,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            96f,
            CanvasAlphaMode.Premultiplied);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetTarget();
        ClearBitmapCache();
        ClearTextLayouts();
        foreach (var fmt in _textFormats.Values)
        {
            try { fmt.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        _textFormats.Clear();
    }
}
