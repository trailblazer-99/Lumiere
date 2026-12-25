namespace Lumiere.Core.Playback;

/// <summary>
/// Pure file-extension to MIME content-type resolver for playback media sources.
/// </summary>
public static class MediaContentTypeResolver
{
    public static string Resolve(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".mkv" => "video/x-matroska",
            ".mp4" => "video/mp4",
            ".m4v" => "video/mp4",
            ".avi" => "video/avi",
            ".mov" => "video/quicktime",
            ".wmv" => "video/x-ms-wmv",
            ".webm" => "video/webm",
            ".ts" => "video/mp2t",
            ".m3u8" => "application/vnd.apple.mpegurl",
            ".mp3" => "audio/mpeg",
            ".flac" => "audio/flac",
            ".wav" => "audio/wav",
            ".wma" => "audio/x-ms-wma",
            ".aac" => "audio/aac",
            ".m4a" => "audio/mp4",
            ".alac" => "audio/mp4",
            ".ogg" => "audio/ogg",
            ".opus" => "audio/opus",
            _ => "video/mp4"
        };
    }
}
