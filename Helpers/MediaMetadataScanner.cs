using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Windows.Storage;
using Windows.Graphics.Imaging;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.Helpers;

public static class MediaMetadataScanner
{
    // Maximum 2 concurrent background metadata extraction pipelines to prevent CPU/memory exhaustion
    private static readonly System.Threading.SemaphoreSlim _scanThrottle = new(2, 2);

    public static async Task ScanMetadataAsync(MediaItem item)
    {
        if (item == null || string.IsNullOrEmpty(item.SourcePath)) return;

        // Skip if already fully scanned with rich container metadata
        if (item.Kind == MediaKind.Video &&
            !string.IsNullOrEmpty(item.Resolution) && item.Resolution != "Unknown" &&
            !string.IsNullOrEmpty(item.Codec) && item.Codec != "Unknown" &&
            item.Bitrate > 0 &&
            !string.IsNullOrEmpty(item.AudioTracksSummary) && item.AudioTracksSummary != "Unknown")
        {
            return;
        }

        if (item.Kind == MediaKind.Audio &&
            !string.IsNullOrEmpty(item.Artist) && item.Artist != "Unknown Artist" &&
            !string.IsNullOrEmpty(item.Album) && item.Album != "Unknown Album" &&
            item.Duration > TimeSpan.Zero &&
            !string.IsNullOrEmpty(item.PosterUrl))
        {
            return;
        }

        await _scanThrottle.WaitAsync();
        try
        {
            string path = item.SourcePath;
            // Get playable path in case it is transcode-redirected
            string? playablePath = await AudioPipelineHelper.GetPlayableFileAsync(path);
            if (string.IsNullOrEmpty(playablePath)) playablePath = path;

            StorageFile? storageFile = null;

            // Try to resolve from FutureAccessList first (most secure & always works for picked files)
            try
            {
                if (Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.ContainsItem(item.Id))
                {
                    storageFile = await Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.GetFileAsync(item.Id);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            long fileSize = 0;
            if (storageFile != null)
            {
                try
                {
                    var basicProps = await storageFile.GetBasicPropertiesAsync();
                    fileSize = (long)basicProps.Size;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (fileSize == 0 && File.Exists(playablePath))
            {
                try
                {
                    var fileInfo = new FileInfo(playablePath);
                    fileSize = fileInfo.Length;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            string resolution = "Unknown";
            string codec = "Unknown";
            uint bitrate = 0;
            double frameRate = 0;
            string? posterUrl = item.PosterUrl;

            // Attempt to query via UWP Storage APIs
            if (storageFile != null)
            {
                try
                {
                    var videoProps = await storageFile.Properties.GetVideoPropertiesAsync();
                    if (videoProps.Width > 0 && videoProps.Height > 0)
                    {
                        resolution = $"{videoProps.Width}x{videoProps.Height}";
                    }
                    bitrate = videoProps.Bitrate;

                    var extraProps = await storageFile.Properties.RetrievePropertiesAsync(new[] { "System.Video.FourCC", "System.Video.FrameRate" });
                    if (extraProps.TryGetValue("System.Video.FourCC", out var fourCcVal) && fourCcVal is string fourCcStr && !string.IsNullOrWhiteSpace(fourCcStr) && !fourCcStr.Equals("und", StringComparison.OrdinalIgnoreCase))
                    {
                        codec = fourCcStr;
                    }
                    if (extraProps.TryGetValue("System.Video.FrameRate", out var frVal) && frVal is uint frUint)
                    {
                        frameRate = frUint / 1000.0;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MediaMetadataScanner] Sandbox UWP storage properties failed: {ex.Message}");
                }
            }

            // Fallback for resolution and codec using TagLib with authorization streams to avoid locks & permissions block
            try
            {
                Stream? stream = null;
                if (storageFile != null)
                {
                    try
                    {
                        var randomAccessStream = await storageFile.OpenAsync(FileAccessMode.Read);
                        stream = randomAccessStream.AsStreamForRead();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                // Fallback to direct Win32 FileStream if storageFile stream failed
                if (stream == null && File.Exists(playablePath))
                {
                    try
                    {
                        stream = new FileStream(playablePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                if (stream != null)
                {
                    using (stream)
                    {
                        TagLib.File? tagFile = null;
                        try
                        {
                            tagFile = TagLib.File.Create(new StreamFileAbstraction(playablePath, stream));
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                        if (tagFile != null)
                        {
                            using (tagFile)
                            {
                                if (tagFile.Properties != null)
                                {
                                    if (codec == "Unknown" || codec == "und" || string.IsNullOrEmpty(codec))
                                    {
                                        var videoCodec = tagFile.Properties.Codecs?.FirstOrDefault(c => c != null && c.MediaTypes == TagLib.MediaTypes.Video)?.Description;
                                        if (!string.IsNullOrEmpty(videoCodec) && !videoCodec.Equals("und", StringComparison.OrdinalIgnoreCase))
                                        {
                                            codec = videoCodec;
                                        }
                                        else if (!string.IsNullOrEmpty(tagFile.Properties.Description) && !tagFile.Properties.Description.Equals("und", StringComparison.OrdinalIgnoreCase))
                                        {
                                            codec = tagFile.Properties.Description;
                                        }
                                    }

                                    if (resolution == "Unknown" || resolution == "0x0" || string.IsNullOrEmpty(resolution))
                                    {
                                        int w = tagFile.Properties.VideoWidth;
                                        int wHeight = tagFile.Properties.VideoHeight;
                                        if (w > 0 && wHeight > 0)
                                        {
                                            resolution = $"{w}x{wHeight}";
                                        }
                                    }
                                }

                                // Extract container tracks and advanced stream metadata
                                var containerTracks = MediaTrackFormatHelper.GetContainerTracks(playablePath);
                                var videoTrack = containerTracks?.Find(t => t.TrackType == 1);
                                if (videoTrack != null)
                                {
                                    if (videoTrack.CodecId.Contains("HEVC") || videoTrack.CodecId.Contains("H265")) codec = "HEVC (H.265)";
                                    else if (videoTrack.CodecId.Contains("AVC") || videoTrack.CodecId.Contains("H264")) codec = "AVC (H.264)";
                                    else if (videoTrack.CodecId.Contains("AV1") || videoTrack.CodecId.Contains("AV01")) codec = "AV1";
                                    else if (videoTrack.CodecId.Contains("VP9")) codec = "VP9";
                                }

                                if (codec == "Unknown" || codec == "und" || string.IsNullOrEmpty(codec))
                                {
                                    string fNameLower = Path.GetFileName(playablePath).ToLowerInvariant();
                                    if (fNameLower.Contains("x265") || fNameLower.Contains("hevc") || fNameLower.Contains("h265")) codec = "HEVC (H.265)";
                                    else if (fNameLower.Contains("x264") || fNameLower.Contains("h264") || fNameLower.Contains("avc")) codec = "AVC (H.264)";
                                    else if (fNameLower.Contains("av1") || fNameLower.Contains("av01")) codec = "AV1";
                                    else if (fNameLower.Contains("vp9")) codec = "VP9";
                                }

                                if (item.Kind == MediaKind.Audio)
                                {
                                    if (tagFile.Tag != null)
                                    {
                                        if (!string.IsNullOrWhiteSpace(tagFile.Tag.Title))
                                        {
                                            item.Title = tagFile.Tag.Title;
                                        }
                                        if (!string.IsNullOrWhiteSpace(tagFile.Tag.FirstPerformer))
                                        {
                                            item.Artist = tagFile.Tag.FirstPerformer;
                                        }
                                        else if (string.IsNullOrEmpty(item.Artist))
                                        {
                                            item.Artist = "Unknown Artist";
                                        }

                                        if (!string.IsNullOrWhiteSpace(tagFile.Tag.Album))
                                        {
                                            item.Album = tagFile.Tag.Album;
                                        }
                                        else if (string.IsNullOrEmpty(item.Album))
                                        {
                                            item.Album = "Unknown Album";
                                        }
                                    }

                                    if (tagFile.Properties != null)
                                    {
                                        if (tagFile.Properties.Duration > TimeSpan.Zero && item.Duration == TimeSpan.Zero)
                                        {
                                            item.Duration = tagFile.Properties.Duration;
                                        }

                                        if (tagFile.Properties.AudioBitrate > 0 && (bitrate == 0 || item.Bitrate == 0))
                                        {
                                            bitrate = (uint)tagFile.Properties.AudioBitrate;
                                        }

                                        if (!string.IsNullOrEmpty(tagFile.Properties.Description) && (codec == "Unknown" || string.IsNullOrEmpty(codec)))
                                        {
                                            codec = tagFile.Properties.Description;
                                        }
                                    }
                                }

                                // Extract embedded album art if poster is missing
                                if (string.IsNullOrEmpty(posterUrl) && tagFile.Tag?.Pictures?.Length > 0)
                                {
                                    try
                                    {
                                        var pic = tagFile.Tag.Pictures[0];
                                        if (pic?.Data?.Data != null && pic.Data.Data.Length > 0)
                                        {
                                            var localFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                                            var thumbDir = Path.Combine(localFolder, "Thumbnails");
                                            Directory.CreateDirectory(thumbDir);
                                            var thumbPath = Path.Combine(thumbDir, $"{item.Id}.jpg");
                                            await File.WriteAllBytesAsync(thumbPath, pic.Data.Data);
                                            posterUrl = thumbPath;
                                        }
                                    }
                                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            // If poster is still missing, extract thumbnail via unified pipeline
            if (string.IsNullOrEmpty(posterUrl))
            {
                posterUrl = await ExtractThumbnailAsync(item);
            }

            // Apply results on main dispatcher to update UI cleanly, or directly if no dispatcher
            void ApplyUpdates()
            {
                try
                {
                    if (string.IsNullOrEmpty(item.Resolution) || item.Resolution == "Unknown")
                    {
                        item.Resolution = resolution;
                    }
                    if (string.IsNullOrEmpty(item.Codec) || item.Codec == "Unknown" || item.Codec.Equals("und", StringComparison.OrdinalIgnoreCase))
                    {
                        item.Codec = codec;
                    }
                    // Populate container properties
                    var cTracks = MediaTrackFormatHelper.GetContainerTracks(playablePath);
                    var aTracks = cTracks.FindAll(t => t.TrackType == 2);
                    var sTracks = cTracks.FindAll(t => t.TrackType == 17);
                    var vTrack = cTracks.Find(t => t.TrackType == 1);

                    if (vTrack != null && vTrack.FrameRate > 0 && frameRate == 0)
                    {
                        frameRate = vTrack.FrameRate;
                    }

                    if (bitrate == 0 && fileSize > 0 && item.Duration.TotalSeconds > 0)
                    {
                        bitrate = (uint)((fileSize * 8) / item.Duration.TotalSeconds);
                    }

                    if (item.Bitrate == 0 && bitrate > 0)
                    {
                        item.Bitrate = bitrate;
                    }
                    if (item.FrameRate == 0 && frameRate > 0)
                    {
                        item.FrameRate = frameRate;
                    }
                    if (item.FileSize == 0 && fileSize > 0)
                    {
                        item.FileSize = fileSize;
                    }
                    if (string.IsNullOrEmpty(item.PosterUrl) && !string.IsNullOrEmpty(posterUrl))
                    {
                        item.PosterUrl = posterUrl;
                    }

                    if (aTracks.Count > 0)
                    {
                        var pAudio = aTracks[0];
                        string pCodec = pAudio.CodecId.Contains("TRUEHD") ? "Dolby TrueHD" :
                                        pAudio.CodecId.Contains("EAC3") ? "Dolby Digital Plus" :
                                        pAudio.CodecId.Contains("AC3") ? "Dolby Digital" :
                                        pAudio.CodecId.Contains("DTS") ? "DTS" :
                                        pAudio.CodecId.Contains("FLAC") ? "FLAC" :
                                        pAudio.CodecId.Contains("AAC") ? "AAC" : pAudio.CodecId;
                        string pChannels = pAudio.Channels == 8 ? "7.1" : pAudio.Channels == 6 ? "5.1" : pAudio.Channels == 2 ? "2.0" : $"{pAudio.Channels}ch";
                        item.AudioFormat = $"{pCodec} {pChannels}";
                        if (!string.IsNullOrEmpty(pAudio.Name) && !pAudio.Name.Equals(pAudio.Language, StringComparison.OrdinalIgnoreCase))
                        {
                            item.AudioFormat = $"{pAudio.Name} ({pCodec})";
                        }

                        var names = new List<string>();
                        foreach (var a in aTracks.Take(3))
                        {
                            string cName = a.CodecId.Contains("TRUEHD") ? "TrueHD" :
                                           a.CodecId.Contains("EAC3") ? "E-AC3" :
                                           a.CodecId.Contains("AC3") ? "AC3" :
                                           a.CodecId.Contains("DTS") ? "DTS" : a.CodecId;
                            if (a.IsCommentary || (!string.IsNullOrEmpty(a.Name) && a.Name.Contains("Commentary", StringComparison.OrdinalIgnoreCase)))
                                names.Add("Commentary");
                            else if (!string.IsNullOrEmpty(a.Name) && a.Name.Contains("Atmos", StringComparison.OrdinalIgnoreCase))
                                names.Add($"{cName} Atmos");
                            else
                                names.Add(cName);
                        }
                        item.AudioTracksSummary = $"{aTracks.Count} Streams ({string.Join(", ", names)})";
                    }

                    if (sTracks.Count > 0)
                    {
                        item.SubtitlesSummary = $"{sTracks.Count} Streams (PGS, SRT, UTF8)";
                    }

                    if (vTrack != null && !string.IsNullOrEmpty(vTrack.Name))
                    {
                        item.Encoder = vTrack.Name;
                    }

                    if (vTrack != null && !string.IsNullOrEmpty(vTrack.HdrFormat))
                    {
                        item.HdrFormat = vTrack.HdrFormat;
                        if (vTrack.BitDepth >= 10 || vTrack.VideoBitDepth >= 10)
                        {
                            item.BitDepth = $"{Math.Max(vTrack.BitDepth, vTrack.VideoBitDepth)}-bit";
                        }
                    }

                    string fName = Path.GetFileName(playablePath);
                    if (Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])(DV|DoVi|Dolby[\s._\-]?Vision)(?:$|[\s._\-\])+])"))
                    {
                        bool isHdrToken = Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])(HDR|HDR10|HDR10\+|HLG)(?:$|[\s._\-\])+])") ||
                                          (vTrack != null && (vTrack.TransferCharacteristics == 16 || vTrack.HdrFormat.Contains("HDR", StringComparison.OrdinalIgnoreCase)));
                        item.HdrFormat = isHdrToken ? "Dolby Vision / HDR10" : "Dolby Vision";
                        item.BitDepth = "10-bit";
                    }
                    else if (Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])(HDR|HDR10|HDR10\+|HLG|ST2084|ST-2084|BT2020|BT\.2020)(?:$|[\s._\-\])+])"))
                    {
                        if (string.IsNullOrEmpty(item.HdrFormat) || item.HdrFormat == "SDR" || item.HdrFormat == "HDR10")
                        {
                            item.HdrFormat = Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])(HDR10\+|HDR10Plus)(?:$|[\s._\-\])+])") ? "HDR10+" :
                                             Regex.IsMatch(fName, @"(?i)(?:^|[\s._\-\[(+])HLG(?:$|[\s._\-\])+])") ? "HLG" : "HDR10";
                        }
                        item.BitDepth = "10-bit";
                    }

                    if (fName.Contains("10bit", StringComparison.OrdinalIgnoreCase) || fName.Contains("10-bit", StringComparison.OrdinalIgnoreCase))
                    {
                        item.BitDepth = "10-bit";
                    }
                    else if (vTrack != null && (vTrack.BitDepth >= 10 || vTrack.VideoBitDepth >= 10))
                    {
                        item.BitDepth = $"{Math.Max(vTrack.BitDepth, vTrack.VideoBitDepth)}-bit";
                    }

                    if (fName.Contains("IMAX", StringComparison.OrdinalIgnoreCase))
                    {
                        item.AspectRatio = "1.90:1 (IMAX Enhanced)";
                    }

                    item.ContainerFormat = Path.GetExtension(playablePath).ToUpperInvariant() switch
                    {
                        ".MKV" => "Matroska Video (.mkv)",
                        ".MP4" => "MPEG-4 Video (.mp4)",
                        ".M4V" => "iTunes Video (.m4v)",
                        ".MOV" => "QuickTime Video (.mov)",
                        ".WEBM" => "WebM Video (.webm)",
                        ".AVI" => "Audio Video Interleave (.avi)",
                        ".WMV" => "Windows Media Video (.wmv)",
                        ".FLAC" => "Free Lossless Audio (.flac)",
                        ".MP3" => "MPEG Layer-3 Audio (.mp3)",
                        ".AAC" => "Advanced Audio Coding (.aac)",
                        _ => Path.GetExtension(playablePath).ToUpperInvariant()
                    };

                    if (item.Kind == MediaKind.Audio)
                    {
                        if (bitrate > 0 && item.Bitrate == 0) item.Bitrate = bitrate;
                        if (!string.IsNullOrEmpty(codec) && (string.IsNullOrEmpty(item.Codec) || item.Codec == "Unknown")) item.Codec = codec;
                        if (string.IsNullOrEmpty(item.AudioFormat) || item.AudioFormat == "Unknown")
                        {
                            item.AudioFormat = !string.IsNullOrEmpty(item.Codec) ? item.Codec : "Audio";
                        }
                        if (string.IsNullOrEmpty(item.BackdropUrl) && !string.IsNullOrEmpty(posterUrl))
                        {
                            item.BackdropUrl = posterUrl;
                        }
                    }

                    // Auto save changes back to cache json debounced
                    Services.MediaLibraryService.RequestDebouncedSave();

                    // If newly discovered metadata indicates HDR or Dolby Vision, update active HDR pipeline
                    if (!string.IsNullOrEmpty(item.HdrFormat) && !item.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (AppServices.Playback.CurrentTrack == item)
                            {
                                var player = AppServices.PlaybackViewModel.Session.MediaPlayer;
                                Windows.Media.Playback.MediaPlaybackItem? currentItem = null;
                                if (player.Source is Windows.Media.Playback.MediaPlaybackItem mpi) currentItem = mpi;
                                else if (player.Source is Windows.Media.Playback.MediaPlaybackList mpl) currentItem = mpl.CurrentItem;
                                AppServices.HdrPipeline.ConfigurePipeline(player, currentItem);
                            }
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MediaMetadataScanner] UI update error: {ex.Message}");
                }
            }

            var dispatcher = App.MainWindowInstance?.DispatcherQueue;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                dispatcher.TryEnqueue(ApplyUpdates);
            }
            else
            {
                ApplyUpdates();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MediaMetadataScanner] Error scanning: {ex.Message}");
        }
        finally
        {
            _scanThrottle.Release();
        }
    }

    public static async Task<string?> ExtractThumbnailAsync(MediaItem item, bool force = false)
    {
        if (item == null || string.IsNullOrEmpty(item.SourcePath)) return null;
        if (!force && !string.IsNullOrEmpty(item.PosterUrl) && !item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) && File.Exists(item.PosterUrl))
        {
            return item.PosterUrl;
        }

        try
        {
            string path = item.SourcePath;
            // 1. Try TagLib embedded artwork first via direct Win32 FileStream (fastest, zero WinRT permission overhead)
            if (File.Exists(path))
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    TagLib.File? tagFile = null;
                    try
                    {
                        try { tagFile = TagLib.File.Create(new StreamFileAbstraction(path, stream)); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        if (tagFile?.Tag?.Pictures?.Length > 0)
                        {
                            var pic = tagFile.Tag.Pictures[0];
                            if (pic?.Data?.Data != null && pic.Data.Data.Length > 0)
                            {
                                var localFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                                var thumbDir = Path.Combine(localFolder, "Thumbnails");
                                Directory.CreateDirectory(thumbDir);
                                var thumbPath = Path.Combine(thumbDir, $"{item.Id}.jpg");
                                await File.WriteAllBytesAsync(thumbPath, pic.Data.Data);
                                if (item.Kind == MediaKind.Video && string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = thumbPath;
                                return thumbPath;
                            }
                        }
                    }
                    finally
                    {
                        tagFile?.Dispose();
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            // 2. If no embedded picture, check if file is accessible via FutureAccessList token
            StorageFile? storageFile = null;
            try
            {
                if (Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.ContainsItem(item.Id))
                {
                    storageFile = await Windows.Storage.AccessCache.StorageApplicationPermissions.FutureAccessList.GetFileAsync(item.Id);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            // 2b. Direct path fallback for local files (works in full-trust packaged win-x64)
            if (storageFile == null && !string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    storageFile = await StorageFile.GetFileFromPathAsync(path);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            // 3. Try Windows Shell Thumbnail if storageFile exists
            if (storageFile != null)
            {
                try
                {
                    var thumbMode = item.Kind == MediaKind.Video
                        ? Windows.Storage.FileProperties.ThumbnailMode.VideosView
                        : Windows.Storage.FileProperties.ThumbnailMode.MusicView;
                    using var thumb = await storageFile.GetThumbnailAsync(thumbMode, 600, Windows.Storage.FileProperties.ThumbnailOptions.UseCurrentScale);
                    // For video items, reject generic file icons (ThumbnailType.Icon) so we fall through to real video frame extraction
                    if (thumb != null && thumb.Size > 0 &&
                        (item.Kind != MediaKind.Video || thumb.Type == Windows.Storage.FileProperties.ThumbnailType.Image))
                    {
                        var localFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                        var thumbDir = Path.Combine(localFolder, "Thumbnails");
                        Directory.CreateDirectory(thumbDir);
                        var thumbPath = Path.Combine(thumbDir, $"{item.Id}.jpg");

                        byte[] rawBytes;
                        using (var ms = new MemoryStream())
                        {
                            using var inStream = thumb.AsStreamForRead();
                            await inStream.CopyToAsync(ms);
                            rawBytes = ms.ToArray();
                        }

                        // If Windows returned a DIB/BMP format stream, transcode it to true JPEG
                        if (rawBytes.Length > 2 && rawBytes[0] == 0x42 && rawBytes[1] == 0x4D)
                        {
                            using var memStream = new MemoryStream(rawBytes);
                            using var rasIn = memStream.AsRandomAccessStream();
                            var decoder = await BitmapDecoder.CreateAsync(rasIn);
                            var pixelData = await decoder.GetPixelDataAsync();

                            using var fileStream = File.Create(thumbPath);
                            using var rasOut = fileStream.AsRandomAccessStream();
                            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, rasOut);
                            encoder.SetPixelData(
                                decoder.BitmapPixelFormat,
                                decoder.BitmapAlphaMode,
                                decoder.PixelWidth,
                                decoder.PixelHeight,
                                decoder.DpiX,
                                decoder.DpiY,
                                pixelData.DetachPixelData());
                            await encoder.FlushAsync();
                        }
                        else
                        {
                            await File.WriteAllBytesAsync(thumbPath, rawBytes);
                        }

                        if (item.Kind == MediaKind.Video && string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = thumbPath;
                        return thumbPath;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                // 4. For videos, extract a random frame using MediaComposition
                if (item.Kind == MediaKind.Video)
                {
                    var frameThumb = await ExtractRandomVideoFrameAsync(item.Id, storageFile);
                    if (!string.IsNullOrEmpty(frameThumb))
                    {
                        if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = frameThumb;
                        return frameThumb;
                    }
                }
            }

            // 5. Fallback via direct Media Foundation if StorageFile was unavailable or MediaComposition failed
            if (item.Kind == MediaKind.Video && !string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    var bgra = MediaFoundationThumbnailExtractor.ExtractThumbnailBgra(path, 1.0, 320, 180);
                    if (bgra != null && bgra.Length > 0)
                    {
                        var localFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                        var thumbDir = Path.Combine(localFolder, "Thumbnails");
                        Directory.CreateDirectory(thumbDir);
                        var thumbPath = Path.Combine(thumbDir, $"{item.Id}_mf.jpg");

                        using var fileStream = File.Create(thumbPath);
                        using var rasOut = fileStream.AsRandomAccessStream();
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, rasOut);
                        encoder.SetPixelData(
                            BitmapPixelFormat.Bgra8,
                            BitmapAlphaMode.Premultiplied,
                            320, 180, 96, 96, bgra);
                        await encoder.FlushAsync();

                        if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = thumbPath;
                        return thumbPath;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }

    /// <summary>
    /// Extracts a frame at a random position (10-50% into the video) using MediaComposition
    /// and saves it as a JPEG thumbnail. Returns the file path on success, or null on failure.
    /// </summary>
    private static async Task<string?> ExtractRandomVideoFrameAsync(string itemId, Windows.Storage.StorageFile storageFile)
    {
        Windows.Media.Editing.MediaComposition? composition = null;
        try
        {
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(storageFile);
            composition = new Windows.Media.Editing.MediaComposition();
            composition.Clips.Add(clip);

            double totalSeconds = clip.OriginalDuration.TotalSeconds;
            if (totalSeconds <= 0) return null;

            // Pick a random position between 10% and 50% of the video duration
            // This avoids intros/credits and usually lands on a representative scene
            var random = new Random();
            double minFraction = 0.05;
            double maxFraction = 0.35;
            double fraction = minFraction + (random.NextDouble() * (maxFraction - minFraction));
            var seekPosition = TimeSpan.FromSeconds(Math.Max(1.0, totalSeconds * fraction));

            using var imageStream = await composition.GetThumbnailAsync(
                seekPosition, 600, 0,
                Windows.Media.Editing.VideoFramePrecision.NearestKeyFrame);

            if (imageStream != null && imageStream.Size > 0)
            {
                var localFolder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                var thumbDir = Path.Combine(localFolder, "Thumbnails");
                Directory.CreateDirectory(thumbDir);
                var thumbPath = Path.Combine(thumbDir, $"{itemId}_frame.jpg");

                using var outStream = File.Create(thumbPath);
                using var inStream = imageStream.AsStreamForRead();
                await inStream.CopyToAsync(outStream);
                return thumbPath;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MediaMetadataScanner] ExtractRandomVideoFrameAsync failed: {ex.Message}");
        }
        finally
        {
            try
            {
                composition?.Clips.Clear();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        return null;
    }
}

public class StreamFileAbstraction : TagLib.File.IFileAbstraction
{
    public StreamFileAbstraction(string name, Stream stream)
    {
        Name = name;
        ReadStream = stream;
        WriteStream = stream;
    }

    public string Name { get; }
    public Stream ReadStream { get; }
    public Stream WriteStream { get; }

    public void CloseStream(Stream stream)
    {
        // Handled by calling method using blocks
    }
}
