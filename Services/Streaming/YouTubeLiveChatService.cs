using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

/// <summary>
/// Official YouTube Live Chat client using <c>liveChatMessages.list</c> strictly obeying
/// Google's server-provided <c>pollingIntervalMillis</c> (minimum 5 s floor), with clean
/// start/stop lifecycle so background quota drain cannot happen.
/// </summary>
public sealed class YouTubeLiveChatService : IYouTubeLiveChatService, IDisposable
{
    private const string ApiBaseUrl = "https://www.googleapis.com/youtube/v3/liveChat/messages";
    private const int MinPollIntervalMs = 5_000;

    private readonly HttpClient _httpClient;
    private readonly IYouTubeAuthService _authService;
    private readonly IYouTubeQuotaTracker _quotaTracker;
    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private string? _nextPageToken;
    private bool _isConnected;
    private volatile bool _disposed;

    public event EventHandler<IReadOnlyList<YouTubeLiveChatMessage>>? MessagesReceived;
    public event EventHandler<string>? StatusChanged;

    public bool IsConnected { get { lock (_sync) return _isConnected; } }

    public YouTubeLiveChatService(
        IHttpClientFactory httpClientFactory,
        IYouTubeAuthService authService,
        IYouTubeQuotaTracker quotaTracker)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereYouTubeApi");
        _authService = authService;
        _quotaTracker = quotaTracker;
    }

    public async Task StartAsync(string liveChatId, CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await StopCoreAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(liveChatId))
            {
                RaiseStatus("Live chat unavailable.");
                return;
            }

            if (!_authService.IsSignedIn && !_authService.HasUserApiKey)
            {
                RaiseStatus("Add an API key or sign in inside YouTube Settings to read live chat.");
                return;
            }

            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_sync)
            {
                if (_disposed)
                {
                    cts.Dispose();
                    return;
                }
                _cts = cts;
                _nextPageToken = null;
                _isConnected = true;
                _pollTask = RunPollLoopAsync(liveChatId.Trim(), cts.Token);
            }
            RaiseStatus("Live chat connected");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync()
    {
        if (_disposed) return;
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        CancellationTokenSource? cts;
        Task? poll;
        lock (_sync)
        {
            cts = _cts;
            poll = _pollTask;
            _cts = null;
            _pollTask = null;
            _isConnected = false;
            _nextPageToken = null;
        }

        if (cts != null)
        {
            try { await cts.CancelAsync().ConfigureAwait(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            cts.Dispose();
        }

        if (poll != null)
        {
            try { await poll.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        RaiseStatus("Live chat paused");
    }

    private void RaiseStatus(string message)
    {
        if (!_disposed) StatusChanged?.Invoke(this, message);
    }

    public async Task<bool> SendMessageAsync(string liveChatId, string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(liveChatId) || string.IsNullOrWhiteSpace(text) ||
            !_authService.IsSignedIn || !_authService.HasWriteScope)
        {
            return false;
        }

        string? token = await _authService.GetValidAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        string body = JsonSerializer.Serialize(new
        {
            snippet = new
            {
                liveChatId = liveChatId.Trim(),
                type = "textMessageEvent",
                textMessageDetails = new { messageText = text.Trim() }
            }
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{ApiBaseUrl}?part=snippet")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                _quotaTracker.RecordDefaultUnits(50);
                try
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                    YouTubeLiveChatMessage? postedMsg = ParseSingleMessageElement(doc.RootElement);
                    if (!_disposed && postedMsg != null)
                    {
                        MessagesReceived?.Invoke(this, new[] { postedMsg });
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                return true;
            }
            string err = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            LumiereMediaPlayer.Services.Diagnostics.LumiereDiagnosticsLogger.Log(
                $"[YouTubeLiveChat] Send failed HTTP {(int)resp.StatusCode}: {(err.Length > 180 ? err[..180] : err)}");
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return false;
    }

    private async Task RunPollLoopAsync(string liveChatId, CancellationToken ct)
    {
        int consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            int delayMs = MinPollIntervalMs;
            try
            {
                string query = $"liveChatId={Uri.EscapeDataString(liveChatId)}&part=snippet,authorDetails&maxResults=100" +
                               (string.IsNullOrWhiteSpace(_nextPageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(_nextPageToken)}");

                string? bearer = _authService.IsSignedIn
                    ? await _authService.GetValidAccessTokenAsync(ct).ConfigureAwait(false)
                    : null;
                string apiKey = _authService.GetUserApiKey();

                HttpRequestMessage req;
                if (!string.IsNullOrWhiteSpace(bearer))
                {
                    req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}?{query}");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                }
                else if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}?{query}&key={Uri.EscapeDataString(apiKey)}");
                }
                else
                {
                    StatusChanged?.Invoke(this, "Live chat requires API key or sign-in.");
                    break;
                }

                using (req)
                using (HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if ((int)resp.StatusCode == 401 && !string.IsNullOrWhiteSpace(bearer) && _authService.IsSignedIn)
                    {
                        string? refreshed = await _authService.ForceRefreshAccessTokenAsync(ct).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(refreshed))
                        {
                            using var retryReq = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}?{query}");
                            retryReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshed);
                            using HttpResponseMessage retryResp = await _httpClient.SendAsync(retryReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                            if (retryResp.IsSuccessStatusCode)
                            {
                                consecutiveFailures = 0;
                                _quotaTracker.RecordDefaultUnits(5);
                                await using var rStream = await retryResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                                var rParsed = await ParseMessagesAsync(rStream, ct).ConfigureAwait(false);
                                _nextPageToken = rParsed.NextPageToken;
                                delayMs = Math.Max(MinPollIntervalMs, rParsed.PollingIntervalMs);
                                if (!_disposed && rParsed.Messages.Count > 0) MessagesReceived?.Invoke(this, rParsed.Messages);
                                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                                continue;
                            }
                        }
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        int code = (int)resp.StatusCode;
                        bool permanent = code is 400 or 403 or 404;
                        consecutiveFailures++;
                        if (permanent || consecutiveFailures >= 5)
                        {
                            RaiseStatus($"Live chat unavailable (HTTP {code}).");
                            break;
                        }
                        delayMs = Math.Min(30_000, MinPollIntervalMs * (1 << Math.Min(3, consecutiveFailures)));
                        RaiseStatus($"Live chat retrying (HTTP {code})...");
                    }
                    else
                    {
                        consecutiveFailures = 0;
                        _quotaTracker.RecordDefaultUnits(5);
                        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        (List<YouTubeLiveChatMessage> messages, string? nextToken, int serverPollMs) =
                            await ParseMessagesAsync(stream, ct).ConfigureAwait(false);
                        _nextPageToken = nextToken;
                        delayMs = Math.Max(MinPollIntervalMs, serverPollMs);

                        if (!_disposed && messages.Count > 0)
                        {
                            MessagesReceived?.Invoke(this, messages);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                RaiseStatus("Live chat reconnecting...");
                delayMs = 10_000;
            }

            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal static async Task<(List<YouTubeLiveChatMessage> Messages, string? NextPageToken, int PollingIntervalMs)> ParseMessagesAsync(
        System.IO.Stream stream,
        CancellationToken ct = default)
    {
        try
        {
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            return ParseMessagesDocument(doc);
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return (new List<YouTubeLiveChatMessage>(), null, MinPollIntervalMs);
        }
    }

    internal static (List<YouTubeLiveChatMessage> Messages, string? NextPageToken, int PollingIntervalMs) ParseMessages(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return ParseMessagesDocument(doc);
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return (new List<YouTubeLiveChatMessage>(), null, MinPollIntervalMs);
        }
    }

    internal static YouTubeLiveChatMessage? ParseSingleMessageElement(JsonElement item)
    {
        if (!item.TryGetProperty("snippet", out JsonElement sn) || sn.ValueKind != JsonValueKind.Object) return null;
        string text = sn.TryGetProperty("displayMessage", out JsonElement dm) ? dm.GetString() ?? string.Empty : string.Empty;
        string ts = string.Empty;
        if (sn.TryGetProperty("publishedAt", out JsonElement pub) &&
            DateTimeOffset.TryParse(pub.GetString(), out DateTimeOffset dt))
        {
            ts = dt.ToLocalTime().ToString("HH:mm");
        }

        bool isSuper = sn.TryGetProperty("superChatDetails", out JsonElement sc) && sc.ValueKind == JsonValueKind.Object;
        string scAmount = isSuper && sc.TryGetProperty("amountDisplayString", out JsonElement amt) ? amt.GetString() ?? string.Empty : string.Empty;

        var msg = new YouTubeLiveChatMessage
        {
            Id = item.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() ?? string.Empty : string.Empty,
            MessageText = text,
            TimestampText = ts,
            IsSuperChat = isSuper,
            SuperChatAmount = scAmount
        };

        if (item.TryGetProperty("authorDetails", out JsonElement ad) && ad.ValueKind == JsonValueKind.Object)
        {
            msg.AuthorName = ad.TryGetProperty("displayName", out JsonElement dn) ? dn.GetString() ?? string.Empty : string.Empty;
            msg.AuthorAvatarUrl = ad.TryGetProperty("profileImageUrl", out JsonElement av) ? av.GetString() ?? string.Empty : string.Empty;
            msg.AuthorChannelId = ad.TryGetProperty("channelId", out JsonElement cid) ? cid.GetString() ?? string.Empty : string.Empty;
            msg.IsChatOwner = ad.TryGetProperty("isChatOwner", out JsonElement own) && own.ValueKind == JsonValueKind.True;
            msg.IsChatModerator = ad.TryGetProperty("isChatModerator", out JsonElement mod) && mod.ValueKind == JsonValueKind.True;
            msg.IsChatSponsor = ad.TryGetProperty("isChatSponsor", out JsonElement sp) && sp.ValueKind == JsonValueKind.True;
            msg.IsVerified = ad.TryGetProperty("isVerified", out JsonElement ver) && ver.ValueKind == JsonValueKind.True;
        }

        return (!string.IsNullOrWhiteSpace(msg.MessageText) || msg.IsSuperChat) ? msg : null;
    }

    private static (List<YouTubeLiveChatMessage> Messages, string? NextPageToken, int PollingIntervalMs) ParseMessagesDocument(JsonDocument doc)
    {
        var list = new List<YouTubeLiveChatMessage>();
        string? nextPage = null;
        int pollMs = MinPollIntervalMs;

        if (doc.RootElement.TryGetProperty("nextPageToken", out JsonElement np) && np.ValueKind == JsonValueKind.String)
        {
            nextPage = np.GetString();
        }
        if (doc.RootElement.TryGetProperty("pollingIntervalMillis", out JsonElement pi) && pi.TryGetInt32(out int ms))
        {
            pollMs = Math.Max(MinPollIntervalMs, ms);
        }
        if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                YouTubeLiveChatMessage? msg = ParseSingleMessageElement(item);
                if (msg != null) list.Add(msg);
            }
        }

        return (list, nextPage, pollMs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _cts;
            _cts = null;
            _pollTask = null;
            _isConnected = false;
        }
        try { cts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        cts?.Dispose();
    }
}
