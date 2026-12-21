using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Windows.Storage;

namespace LumiereMediaPlayer.Helpers;

/// <summary>Temporary, read-only HDR capability diagnostics for the Netflix host.</summary>
internal static class NetflixHdrDiagnostics
{
    private static readonly SemaphoreSlim LogLock = new(1, 1);

    public static async Task RecordAsync(CoreWebView2 webView)
    {
        try
        {
            // WebView2 and the display manager are accessed on the UI thread.
            var display = AppServices.DisplayManager;
            bool hdrActive = display.IsHdrActive;
            bool supportsHdr10 = display.SupportsHdr10;
            bool canStreamHdr = display.CanStreamHdr;
            string colorMode = display.CurrentColorKind.ToString();
            string runtimeVersion = webView.Environment.BrowserVersionString;
            string result = await webView.ExecuteScriptAsync("""
                ({
                    dynamicRangeHigh: matchMedia('(dynamic-range: high)').matches,
                    videoDynamicRangeHigh: matchMedia('(video-dynamic-range: high)').matches,
                    colorDepth: screen.colorDepth
                })
                """);

            using JsonDocument page = JsonDocument.Parse(result);
            string entry = JsonSerializer.Serialize(new
            {
                timestamp = DateTimeOffset.Now,
                runtimeVersion,
                windows = new { hdrActive, supportsHdr10, canStreamHdr, colorMode },
                page = page.RootElement
            });

            string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "netflix-hdr-diagnostics.log");
            await LogLock.WaitAsync();
            try
            {
                const long MaxLogBytes = 2 * 1024 * 1024;
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    string backupPath = path + ".old";
                    File.Move(path, backupPath, overwrite: true);
                }

                await File.AppendAllTextAsync(path, entry + Environment.NewLine);
            }
            finally
            {
                LogLock.Release();
            }

            Debug.WriteLine($"[Netflix HDR] Diagnostics saved to {path}");
        }
        catch (Exception ex)
        {
            // Diagnostics must never interrupt navigation or playback.
            Debug.WriteLine($"[Netflix HDR] Diagnostics unavailable: {ex.Message}");
        }
    }
}
