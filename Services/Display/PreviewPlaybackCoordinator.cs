using LumiereMediaPlayer.Helpers;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace LumiereMediaPlayer.Services.Display;

/// <summary>
/// Shared media-source creation, MIME mapping, and thumbnail loading helpers for video hover previews.
/// </summary>
internal static class PreviewPlaybackCoordinator
{
    internal readonly record struct PreviewMediaSourceResult(
        MediaSource? Source,
        Stream? FileStream,
        IRandomAccessStream? RandomAccessStream);

    internal static string GetVideoContentType(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".mkv" => "video/x-matroska",
            ".mp4" or ".m4v" => "video/mp4",
            ".avi" => "video/avi",
            ".mov" => "video/quicktime",
            ".wmv" => "video/x-ms-wmv",
            ".webm" => "video/webm",
            ".flv" => "video/x-flv",
            ".ts" => "video/mp2t",
            _ => "video/mp4"
        };
    }

    internal static async Task LoadEpisodeThumbnailAsync(MediaItem episode, Image targetImage, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || targetImage == null) return;
        if (string.IsNullOrWhiteSpace(episode.SourcePath) || !File.Exists(episode.SourcePath)) return;

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(episode.SourcePath);
            if (ct.IsCancellationRequested) return;

            using var thumb = await file.GetThumbnailAsync(
                ThumbnailMode.VideosView,
                400,
                ThumbnailOptions.UseCurrentScale);

            if (ct.IsCancellationRequested) return;

            if (thumb != null && thumb.Size > 0)
            {
                var bmp = new BitmapImage { DecodePixelWidth = 200 };
                using var stream = thumb.CloneStream();
                await bmp.SetSourceAsync(stream);
                if (!ct.IsCancellationRequested)
                {
                    targetImage.Source = bmp;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    internal static async Task<PreviewMediaSourceResult> CreateMediaSourceForPathAsync(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return default;
        }

        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return new PreviewMediaSourceResult(MediaSource.CreateFromUri(uri), null, null);
        }

        if (!File.Exists(path))
        {
            return default;
        }

        // 1. Primary: Direct Win32 FileStream with explicit MIME content type
        try
        {
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
            var ras = fs.AsRandomAccessStream();
            return new PreviewMediaSourceResult(MediaSource.CreateFromStream(ras, GetVideoContentType(path)), fs, ras);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PreviewPlaybackCoordinator] Direct Win32 stream creation failed, falling back: {ex.Message}");
        }

        if (ct.IsCancellationRequested) return default;

        // 2. Fallback to StorageFile
        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(path);
            if (ct.IsCancellationRequested) return default;
            return new PreviewMediaSourceResult(MediaSource.CreateFromStorageFile(storageFile), null, null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PreviewPlaybackCoordinator] StorageFile fallback failed, falling back: {ex.Message}");
        }

        if (ct.IsCancellationRequested) return default;

        // 3. Fallback to Win32 URI scheme
        try
        {
            return new PreviewMediaSourceResult(MediaSource.CreateFromUri(new Uri(path)), null, null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PreviewPlaybackCoordinator] CreateFromUri fallback failed: {ex.Message}");
            return default;
        }
    }
}
