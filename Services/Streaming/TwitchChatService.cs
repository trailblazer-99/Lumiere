using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

/// <summary>
/// Official Twitch EventSub WebSocket chat client (channel.chat.message v1) + Helix Send Chat.
/// Uses built-in System.Net.WebSockets.ClientWebSocket over wss:// with zero third-party packages.
/// </summary>
public sealed class TwitchChatService : ITwitchChatService, IDisposable
{
    private const string EventSubWsUrl = "wss://eventsub.wss.twitch.tv/ws";
    private const string AnonymousIrcWsUrl = "wss://irc-ws.chat.twitch.tv:443";
    private const string SubscriptionsUrl = "https://api.twitch.tv/helix/eventsub/subscriptions";
    private const string SendMessageUrl = "https://api.twitch.tv/helix/chat/messages";

    private const int MaxDedupMessageIds = 250;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly ITwitchAuthService _authService;
    private readonly ITwitchService _twitchService;
    private readonly TwitchThirdPartyEmoteService? _thirdPartyEmotes;
    private readonly Lock _lifecycleLock = new();
    private readonly ConcurrentDictionary<string, TwitchBadgeInfo> _badgeMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _emoteMap = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TwitchThirdPartyEmote> _thirdPartyEmoteMap = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _cheermoteMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenMessageIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenMessageOrder = new();
    private readonly List<string> _activeSubscriptionIds = [];

    private CancellationTokenSource? _sessionCts;
    private ClientWebSocket? _socket;
    private Task? _receiveTask;
    private string? _activeBroadcasterId;
    private string? _activeBroadcasterLogin;
    private TwitchChatConnectionState _connectionState = TwitchChatConnectionState.Disconnected;
    private bool _isDarkTheme = true;

    public event EventHandler<TwitchChatMessage>? MessageReceived;
    public event EventHandler<TwitchChatModerationEvent>? ModerationReceived;
    public event EventHandler<TwitchChatConnectionState>? ConnectionStateChanged;
    public event EventHandler<string>? NoticeReceived;

    public TwitchChatConnectionState ConnectionState
    {
        get { lock (_lifecycleLock) return _connectionState; }
    }

    public string? ActiveBroadcasterId
    {
        get { lock (_lifecycleLock) return _activeBroadcasterId; }
    }

    public TwitchChatService(
        IHttpClientFactory httpClientFactory,
        ITwitchAuthService authService,
        ITwitchService twitchService,
        TwitchThirdPartyEmoteService? thirdPartyEmotes = null)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereTwitchApi");
        _authService = authService;
        _twitchService = twitchService;
        _thirdPartyEmotes = thirdPartyEmotes;
    }

    public async Task ConnectToChannelAsync(
        string broadcasterId,
        string broadcasterLogin,
        bool isDarkTheme = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId) && string.IsNullOrWhiteSpace(broadcasterLogin))
        {
            return;
        }

        await DisconnectAsync().ConfigureAwait(false);

        CancellationTokenSource cts;
        lock (_lifecycleLock)
        {
            _activeBroadcasterId = string.IsNullOrWhiteSpace(broadcasterId) ? null : broadcasterId;
            _activeBroadcasterLogin = broadcasterLogin;
            _isDarkTheme = isDarkTheme;
            cts = new CancellationTokenSource();
            _sessionCts = cts;
        }

        SetState(TwitchChatConnectionState.Connecting);

        if (!_authService.IsSignedIn || string.IsNullOrWhiteSpace(broadcasterId))
        {
            if (string.IsNullOrWhiteSpace(broadcasterLogin))
            {
                SetState(TwitchChatConnectionState.Disconnected);
                NoticeReceived?.Invoke(this, "Sign in with Twitch to join live EventSub chat.");
                return;
            }

            if (_thirdPartyEmotes != null)
            {
                _ = HydrateThirdPartyOnlyAsync(broadcasterId, cts.Token);
            }
            _receiveTask = Task.Run(() => RunAnonymousIrcLoopAsync(broadcasterLogin.Trim().ToLowerInvariant(), cts.Token), CancellationToken.None);
            return;
        }

        // Preload official Twitch badges, emotes, cheermotes & third-party emotes in parallel.
        _ = HydrateAssetsAsync(broadcasterId, isDarkTheme, cts.Token);

        _receiveTask = Task.Run(() => RunEventSubLoopAsync(EventSubWsUrl, broadcasterId, cts.Token), CancellationToken.None);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        CancellationTokenSource? cts;
        ClientWebSocket? socket;
        Task? receiveTask;
        List<string> subIds;

        lock (_lifecycleLock)
        {
            cts = _sessionCts;
            _sessionCts = null;
            socket = _socket;
            _socket = null;
            receiveTask = _receiveTask;
            _receiveTask = null;
            subIds = [.. _activeSubscriptionIds];
            _activeSubscriptionIds.Clear();
            _activeBroadcasterId = null;
            _activeBroadcasterLogin = null;
            _seenMessageIds.Clear();
            _seenMessageOrder.Clear();
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        if (socket != null)
        {
            await CloseAndDisposeSocketAsync(socket).ConfigureAwait(false);
        }

        foreach (string subId in subIds)
        {
            await TryDeleteSubscriptionAsync(subId).ConfigureAwait(false);
        }

        if (receiveTask != null)
        {
            try
            {
                await receiveTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        cts?.Dispose();
        _badgeMap.Clear();
        _emoteMap.Clear();
        _thirdPartyEmoteMap.Clear();
        _cheermoteMap.Clear();
        SetState(TwitchChatConnectionState.Disconnected);
    }

    public async Task<(bool Success, string ErrorMessage)> SendMessageAsync(
        string broadcasterId,
        string message,
        string? replyParentMessageId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId) || string.IsNullOrWhiteSpace(message))
        {
            return (false, "Enter a message to send.");
        }

        string clientId = _authService.GetEffectiveClientId();
        string? token = await _authService.GetValidAccessTokenAsync(false, cancellationToken).ConfigureAwait(false);
        string? senderId = _authService.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(senderId))
        {
            return (false, "Sign in with Twitch to send messages.");
        }

        string trimmed = message.Trim();
        if (trimmed.Length > 500)
        {
            trimmed = trimmed[..500];
        }

        string payload = string.IsNullOrWhiteSpace(replyParentMessageId)
            ? JsonSerializer.Serialize(new
            {
                broadcaster_id = broadcasterId,
                sender_id = senderId,
                message = trimmed
            })
            : JsonSerializer.Serialize(new
            {
                broadcaster_id = broadcasterId,
                sender_id = senderId,
                message = trimmed,
                reply_parent_message_id = replyParentMessageId
            });

        using HttpResponseMessage? res = await SendAuthorizedWith401RetryAsync(
            () => new HttpRequestMessage(HttpMethod.Post, SendMessageUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            },
            clientId,
            token,
            cancellationToken).ConfigureAwait(false);
        if (res == null)
        {
            return (false, "Sign in with Twitch to send messages.");
        }

        string body = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            return (false, $"Failed to send message ({(int)res.StatusCode}).");
        }

        try
        {
            TwitchHelixResponse<TwitchSendChatResponse>? parsed =
                JsonSerializer.Deserialize<TwitchHelixResponse<TwitchSendChatResponse>>(body, JsonOptions);
            TwitchSendChatResponse? result = parsed?.Data.Count > 0 ? parsed.Data[0] : null;
            if (result != null && !result.IsSent)
            {
                return (false, result.DropReason?.Message ?? "Message could not be sent to chat.");
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return (true, string.Empty);
    }

    public void Dispose()
    {
        try
        {
            CancellationTokenSource? cts;
            ClientWebSocket? socket;
            lock (_lifecycleLock)
            {
                cts = _sessionCts;
                _sessionCts = null;
                socket = _socket;
                _socket = null;
            }
            cts?.Cancel();
            socket?.Dispose();
            cts?.Dispose();
            _badgeMap.Clear();
            _emoteMap.Clear();
            _cheermoteMap.Clear();
            _thirdPartyEmoteMap.Clear();
            lock (_lifecycleLock) { _activeSubscriptionIds.Clear(); }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task HydrateThirdPartyOnlyAsync(string? broadcasterId, CancellationToken ct)
    {
        if (_thirdPartyEmotes == null) return;
        try
        {
            TwitchThirdPartyEmotePack pack = await _thirdPartyEmotes.GetEmotesForChannelAsync(broadcasterId, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            foreach (var kv in pack.ByName)
            {
                _thirdPartyEmoteMap[kv.Key] = kv.Value;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task HydrateAssetsAsync(string broadcasterId, bool isDarkTheme, CancellationToken ct)
    {
        try
        {
            Task<IReadOnlyDictionary<string, TwitchBadgeInfo>> badgesTask = _twitchService.GetBadgeMapAsync(broadcasterId, ct);
            Task<IReadOnlyDictionary<string, string>> emotesTask = _twitchService.GetEmoteMapAsync(broadcasterId, isDarkTheme, ct);
            Task<IReadOnlyDictionary<string, string>> cheerTask = _twitchService.GetCheermoteMapAsync(broadcasterId, isDarkTheme, ct);
            Task<TwitchThirdPartyEmotePack>? thirdPartyTask = _thirdPartyEmotes?.GetEmotesForChannelAsync(broadcasterId, ct);
            await Task.WhenAll(
                badgesTask,
                emotesTask,
                cheerTask,
                thirdPartyTask ?? Task.FromResult(new TwitchThirdPartyEmotePack(new Dictionary<string, TwitchThirdPartyEmote>(), []))).ConfigureAwait(false);

            if (ct.IsCancellationRequested) return;
            foreach (var kv in await badgesTask.ConfigureAwait(false))
            {
                _badgeMap[kv.Key] = kv.Value;
            }
            foreach (var kv in await emotesTask.ConfigureAwait(false))
            {
                _emoteMap[kv.Key] = kv.Value;
            }
            foreach (var kv in await cheerTask.ConfigureAwait(false))
            {
                _cheermoteMap[kv.Key] = kv.Value;
            }
            if (thirdPartyTask != null)
            {
                TwitchThirdPartyEmotePack pack = await thirdPartyTask.ConfigureAwait(false);
                foreach (var kv in pack.ByName)
                {
                    _thirdPartyEmoteMap[kv.Key] = kv.Value;
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task RunAnonymousIrcLoopAsync(string channelLogin, CancellationToken ct)
    {
        int attempt = 0;
        string anonNick = $"justinfan{Random.Shared.Next(10000, 99999)}";
        while (!ct.IsCancellationRequested)
        {
            var ws = new ClientWebSocket();
            try
            {
                lock (_lifecycleLock)
                {
                    if (ct.IsCancellationRequested)
                    {
                        ws.Dispose();
                        return;
                    }
                    _socket = ws;
                }

                await ws.ConnectAsync(new Uri(AnonymousIrcWsUrl), ct).ConfigureAwait(false);
                await SendIrcLineAsync(ws, "CAP REQ :twitch.tv/tags twitch.tv/commands", ct).ConfigureAwait(false);
                await SendIrcLineAsync(ws, $"NICK {anonNick}", ct).ConfigureAwait(false);
                await SendIrcLineAsync(ws, $"JOIN #{channelLogin}", ct).ConfigureAwait(false);

                attempt = 0;
                SetState(TwitchChatConnectionState.Connected);
                NoticeReceived?.Invoke(this, "Read-only chat connected (sign in to send messages).");

                var buffer = new byte[16 * 1024];
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    string? rawBatch = await ReceiveFullTextMessageAsync(ws, buffer, ct).ConfigureAwait(false);
                    if (rawBatch == null) break;

                    foreach (string rawLine in rawBatch.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (rawLine.StartsWith("PING ", StringComparison.Ordinal))
                        {
                            string payload = rawLine.Length > 5 ? rawLine[5..] : ":tmi.twitch.tv";
                            await SendIrcLineAsync(ws, $"PONG {payload}", ct).ConfigureAwait(false);
                            continue;
                        }

                        if (rawLine.Contains(" CLEARMSG ", StringComparison.Ordinal))
                        {
                            string? targetId = ExtractIrcTag(rawLine, "target-msg-id");
                            if (!string.IsNullOrWhiteSpace(targetId))
                            {
                                ModerationReceived?.Invoke(this, new TwitchChatModerationEvent(TwitchChatModerationKind.MessageDeleted, MessageId: targetId));
                            }
                            continue;
                        }

                        if (rawLine.Contains(" CLEARCHAT ", StringComparison.Ordinal))
                        {
                            string? targetUser = ExtractIrcTag(rawLine, "target-user-id");
                            ModerationReceived?.Invoke(this, string.IsNullOrWhiteSpace(targetUser)
                                ? new TwitchChatModerationEvent(TwitchChatModerationKind.ChatCleared)
                                : new TwitchChatModerationEvent(TwitchChatModerationKind.UserMessagesCleared, TargetUserId: targetUser));
                            continue;
                        }

                        TwitchChatMessage? msg = ParseIrcLine(rawLine, _thirdPartyEmoteMap, _isDarkTheme);
                        if (msg != null && TryMarkMessageSeen(msg.MessageId))
                        {
                            MessageReceived?.Invoke(this, msg);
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
            }
            finally
            {
                lock (_lifecycleLock)
                {
                    if (ReferenceEquals(_socket, ws)) _socket = null;
                }
                await CloseAndDisposeSocketAsync(ws).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested) break;
            attempt++;
            if (attempt > 5)
            {
                SetState(TwitchChatConnectionState.Error);
                NoticeReceived?.Invoke(this, "Disconnected from read-only Twitch chat.");
                return;
            }
            SetState(TwitchChatConnectionState.Reconnecting);
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, attempt))), ct).ConfigureAwait(false);
        }
    }

    private static Task SendIrcLineAsync(ClientWebSocket ws, string line, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\r\n");
        return ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static string? ExtractIrcTag(string line, string tagName)
    {
        if (!line.StartsWith('@')) return null;
        int spaceIdx = line.IndexOf(' ');
        if (spaceIdx <= 1) return null;
        foreach (string pair in line[1..spaceIdx].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0 && string.Equals(pair[..eq], tagName, StringComparison.Ordinal))
            {
                return pair[(eq + 1)..];
            }
        }
        return null;
    }

    internal static TwitchChatMessage? ParseIrcLine(
        string rawLine,
        IReadOnlyDictionary<string, TwitchThirdPartyEmote>? thirdPartyEmotes = null,
        bool isDarkTheme = true)
    {
        if (string.IsNullOrWhiteSpace(rawLine)) return null;
        bool isPrivMsg = rawLine.Contains(" PRIVMSG #", StringComparison.Ordinal);
        bool isNotice = !isPrivMsg && rawLine.Contains(" USERNOTICE #", StringComparison.Ordinal);
        if (!isPrivMsg && !isNotice) return null;

        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        string rest = rawLine;
        if (rest.StartsWith('@'))
        {
            int sp = rest.IndexOf(' ');
            if (sp <= 1) return null;
            foreach (string pair in rest[1..sp].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) tags[pair[..eq]] = pair[(eq + 1)..];
            }
            rest = rest[(sp + 1)..];
        }

        string login = string.Empty;
        if (rest.StartsWith(':'))
        {
            int bang = rest.IndexOf('!');
            if (bang > 1) login = rest[1..bang];
        }

        int msgSep = rest.IndexOf(" :", StringComparison.Ordinal);
        string text = msgSep >= 0 && msgSep + 2 <= rest.Length ? rest[(msgSep + 2)..] : string.Empty;

        string displayName = tags.TryGetValue("display-name", out string? dn) && !string.IsNullOrWhiteSpace(dn) ? dn : login;
        string color = tags.TryGetValue("color", out string? c) && !string.IsNullOrWhiteSpace(c) ? c : "#9146FF";
        string id = tags.TryGetValue("id", out string? mid) && !string.IsNullOrWhiteSpace(mid) ? mid : Guid.NewGuid().ToString("N");
        string userId = tags.TryGetValue("user-id", out string? uid) ? uid : string.Empty;

        var msg = new TwitchChatMessage
        {
            MessageId = id,
            ChatterUserId = userId,
            ChatterUserLogin = login,
            ChatterUserName = string.IsNullOrWhiteSpace(displayName) ? "Twitch" : displayName,
            ColorHex = color,
            RawText = text,
            Timestamp = DateTimeOffset.Now,
            IsNotification = isNotice,
            SystemTitle = isNotice && tags.TryGetValue("system-msg", out string? sm) ? sm.Replace("\\s", " ", StringComparison.Ordinal) : null,
            AccentColorHex = isNotice ? "#9146FF" : null
        };

        if (tags.TryGetValue("reply-parent-msg-id", out string? rId) && !string.IsNullOrWhiteSpace(rId))
        {
            msg.ReplyParentMessageId = rId;
            msg.ReplyParentUserName = tags.TryGetValue("reply-parent-display-name", out string? rUser) ? rUser : null;
            msg.ReplyParentText = tags.TryGetValue("reply-parent-msg-body", out string? rBody) ? rBody.Replace("\\s", " ", StringComparison.Ordinal) : null;
        }

        // Parse Twitch native emotes tag ("id:start-end,start-end/id2:start-end").
        var emoteRanges = new List<(int Start, int End, string EmoteId)>();
        if (!string.IsNullOrEmpty(text) && tags.TryGetValue("emotes", out string? emTag) && !string.IsNullOrWhiteSpace(emTag))
        {
            foreach (string entry in emTag.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = entry.IndexOf(':');
                if (colon <= 0) continue;
                string eId = entry[..colon];
                foreach (string span in entry[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    int dash = span.IndexOf('-');
                    if (dash > 0 &&
                        int.TryParse(span[..dash], out int s) &&
                        int.TryParse(span[(dash + 1)..], out int e) &&
                        s >= 0 && e >= s && e < text.Length)
                    {
                        emoteRanges.Add((s, e, eId));
                    }
                }
            }
            emoteRanges.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        int cursor = 0;
        foreach (var (start, end, eId) in emoteRanges)
        {
            if (start < cursor) continue;
            if (start > cursor) AddTextWithLinks(msg.Fragments, text[cursor..start]);
            string token = text.Substring(start, end - start + 1);
            msg.Fragments.Add(new TwitchChatFragment
            {
                Kind = TwitchChatFragmentKind.Emote,
                Text = token,
                EmoteId = eId,
                EmoteImageUrl = TwitchUrlHelper.BuildEmoteUrl(eId, "static", isDarkTheme ? "dark" : "light", "2.0")
            });
            cursor = end + 1;
        }
        if (cursor < text.Length) AddTextWithLinks(msg.Fragments, text[cursor..]);

        if (thirdPartyEmotes is { Count: > 0 })
        {
            ExpandThirdPartyEmotes(msg, thirdPartyEmotes);
        }
        return msg;
    }

    internal static void ExpandThirdPartyEmotes(
        TwitchChatMessage message,
        IReadOnlyDictionary<string, TwitchThirdPartyEmote> thirdPartyMap)
    {
        if (message.Fragments.Count == 0 || thirdPartyMap.Count == 0) return;
        var expanded = new List<TwitchChatFragment>(message.Fragments.Count);
        foreach (TwitchChatFragment frag in message.Fragments)
        {
            if (frag.Kind != TwitchChatFragmentKind.Text || string.IsNullOrEmpty(frag.Text))
            {
                expanded.Add(frag);
                continue;
            }

            string[] parts = frag.Text.Split(' ');
            for (int i = 0; i < parts.Length; i++)
            {
                string word = parts[i];
                if (i > 0)
                {
                    expanded.Add(new TwitchChatFragment { Kind = TwitchChatFragmentKind.Text, Text = " " });
                }

                if (!string.IsNullOrEmpty(word) && thirdPartyMap.TryGetValue(word, out TwitchThirdPartyEmote? emote))
                {
                    expanded.Add(new TwitchChatFragment
                    {
                        Kind = TwitchChatFragmentKind.Emote,
                        Text = word,
                        EmoteId = $"{emote.Provider}:{emote.Name}",
                        EmoteImageUrl = emote.ImageUrl
                    });
                }
                else if (!string.IsNullOrEmpty(word))
                {
                    expanded.Add(new TwitchChatFragment { Kind = TwitchChatFragmentKind.Text, Text = word });
                }
            }
        }
        message.Fragments.Clear();
        message.Fragments.AddRange(expanded);
    }

    internal static bool IsValidReconnectUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase) &&
               TwitchUrlHelper.IsTwitchHost(uri.Host);
    }

    private bool TryMarkMessageSeen(string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return true;
        }

        lock (_lifecycleLock)
        {
            if (!_seenMessageIds.Add(messageId))
            {
                return false;
            }

            _seenMessageOrder.Enqueue(messageId);
            while (_seenMessageOrder.Count > MaxDedupMessageIds)
            {
                string evicted = _seenMessageOrder.Dequeue();
                _seenMessageIds.Remove(evicted);
            }
            return true;
        }
    }

    private static async Task CloseAndDisposeSocketAsync(ClientWebSocket socket)
    {
        try
        {
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", closeCts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        finally
        {
            socket.Dispose();
        }
    }

    private async Task<HttpResponseMessage?> SendAuthorizedWith401RetryAsync(
        Func<HttpRequestMessage> requestFactory,
        string clientId,
        string initialToken,
        CancellationToken ct)
    {
        string? token = initialToken;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpRequestMessage req = requestFactory();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("Client-Id", clientId);
            HttpResponseMessage res = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized && attempt == 0)
            {
                res.Dispose();
                token = await _authService.GetValidAccessTokenAsync(forceRefresh: true, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(token))
                {
                    return null;
                }
                continue;
            }
            return res;
        }
        return null;
    }

    private async Task RunEventSubLoopAsync(string initialUrl, string broadcasterId, CancellationToken ct)
    {
        string targetUrl = initialUrl;
        ClientWebSocket? handedOffSocket = null;
        int attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            ClientWebSocket ws = handedOffSocket ?? new ClientWebSocket();
            bool ownsPreConnected = handedOffSocket != null;
            handedOffSocket = null;
            bool isReconnectSwap = false;
            bool shouldBackoff = false;
            bool receivedHealthyMessage = false;

            try
            {
                lock (_lifecycleLock)
                {
                    if (ct.IsCancellationRequested)
                    {
                        ws.Dispose();
                        return;
                    }
                    _socket = ws;
                }

                if (!ownsPreConnected)
                {
                    await ws.ConnectAsync(new Uri(targetUrl), ct).ConfigureAwait(false);
                }

                TimeSpan keepaliveTimeout = TimeSpan.FromSeconds(30);

                var buffer = new byte[16 * 1024];
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readTimeoutCts.CancelAfter(keepaliveTimeout);

                    string? json = await ReceiveFullTextMessageAsync(ws, buffer, readTimeoutCts.Token).ConfigureAwait(false);
                    if (json == null)
                    {
                        shouldBackoff = true;
                        break;
                    }

                    using JsonDocument envDoc = JsonDocument.Parse(json);
                    (string? messageType, string? reconnectUrl, int? keepaliveSec) = InspectEnvelope(envDoc);
                    if (keepaliveSec is > 0)
                    {
                        keepaliveTimeout = TimeSpan.FromSeconds(keepaliveSec.Value + 10);
                    }

                    switch (messageType)
                    {
                        case "session_welcome":
                            if (!ownsPreConnected)
                            {
                                string? sessionId = ExtractSessionId(envDoc);
                                if (!string.IsNullOrWhiteSpace(sessionId))
                                {
                                    List<string> newSubIds = await SubscribeChannelTopicsAsync(sessionId, broadcasterId, ct).ConfigureAwait(false);
                                    if (newSubIds.Count > 0)
                                    {
                                        lock (_lifecycleLock)
                                        {
                                            _activeSubscriptionIds.Clear();
                                            _activeSubscriptionIds.AddRange(newSubIds);
                                        }
                                        attempt = 0;
                                        receivedHealthyMessage = true;
                                        SetState(TwitchChatConnectionState.Connected);
                                    }
                                    else
                                    {
                                        SetState(TwitchChatConnectionState.Error);
                                        NoticeReceived?.Invoke(this, "Could not subscribe to Twitch chat via EventSub.");
                                        return;
                                    }
                                }
                            }
                            else
                            {
                                attempt = 0;
                                receivedHealthyMessage = true;
                            }
                            break;

                        case "session_keepalive":
                            attempt = 0;
                            receivedHealthyMessage = true;
                            break;

                        case "session_reconnect":
                            if (IsValidReconnectUrl(reconnectUrl))
                            {
                                SetState(TwitchChatConnectionState.Reconnecting);
                                ClientWebSocket? replacement = await PerformZeroDowntimeReconnectAsync(reconnectUrl!, broadcasterId, ct).ConfigureAwait(false);
                                if (replacement != null)
                                {
                                    handedOffSocket = replacement;
                                    isReconnectSwap = true;
                                }
                                else
                                {
                                    targetUrl = reconnectUrl!;
                                    isReconnectSwap = true;
                                }
                            }
                            break;

                        case "notification":
                            attempt = 0;
                            receivedHealthyMessage = true;
                            if (!ct.IsCancellationRequested)
                            {
                                DispatchNotificationEnvelope(json);
                            }
                            break;

                        case "revocation":
                            SetState(TwitchChatConnectionState.Error);
                            NoticeReceived?.Invoke(this, "Chat subscription was revoked by Twitch. Please sign in again.");
                            return;
                    }

                    if (isReconnectSwap)
                    {
                        break;
                    }
                }

                if (!isReconnectSwap && !ct.IsCancellationRequested)
                {
                    // Never keep retrying a single-use reconnect_url after an unexpected disconnect.
                    targetUrl = initialUrl;
                    shouldBackoff = true;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                if (ct.IsCancellationRequested) break;
                targetUrl = initialUrl;
                shouldBackoff = true;
            }
            finally
            {
                lock (_lifecycleLock)
                {
                    if (ReferenceEquals(_socket, ws))
                    {
                        _socket = null;
                    }
                }
                await CloseAndDisposeSocketAsync(ws).ConfigureAwait(false);
            }

            if (shouldBackoff && !isReconnectSwap && !ct.IsCancellationRequested)
            {
                attempt = receivedHealthyMessage ? 1 : attempt + 1;
                if (attempt > 5)
                {
                    SetState(TwitchChatConnectionState.Error);
                    NoticeReceived?.Invoke(this, "Disconnected from Twitch chat.");
                    return;
                }
                SetState(TwitchChatConnectionState.Reconnecting);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, Math.Pow(2, attempt))), ct).ConfigureAwait(false);
            }
        }

        if (handedOffSocket != null)
        {
            await CloseAndDisposeSocketAsync(handedOffSocket).ConfigureAwait(false);
        }
    }

    private async Task<ClientWebSocket?> PerformZeroDowntimeReconnectAsync(string reconnectUrl, string broadcasterId, CancellationToken ct)
    {
        var nextSocket = new ClientWebSocket();
        try
        {
            await nextSocket.ConnectAsync(new Uri(reconnectUrl), ct).ConfigureAwait(false);
            using var welcomeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            welcomeCts.CancelAfter(TimeSpan.FromSeconds(10));
            var buffer = new byte[16 * 1024];
            string? welcomeJson = await ReceiveFullTextMessageAsync(nextSocket, buffer, welcomeCts.Token).ConfigureAwait(false);
            if (welcomeJson == null)
            {
                nextSocket.Dispose();
                return null;
            }

            string? newSessionId = ExtractSessionId(welcomeJson);
            if (string.IsNullOrWhiteSpace(newSessionId))
            {
                nextSocket.Dispose();
                return null;
            }

            List<string> newSubIds = await SubscribeChannelTopicsAsync(newSessionId, broadcasterId, ct).ConfigureAwait(false);
            if (newSubIds.Count == 0)
            {
                await CloseAndDisposeSocketAsync(nextSocket).ConfigureAwait(false);
                return null;
            }

            List<string> oldSubIds;
            lock (_lifecycleLock)
            {
                oldSubIds = [.. _activeSubscriptionIds];
                _activeSubscriptionIds.Clear();
                _activeSubscriptionIds.AddRange(newSubIds);
            }

            foreach (string oldId in oldSubIds)
            {
                _ = TryDeleteSubscriptionAsync(oldId);
            }

            SetState(TwitchChatConnectionState.Connected);
            return nextSocket;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            await CloseAndDisposeSocketAsync(nextSocket).ConfigureAwait(false);
            return null;
        }
    }

    private async Task<List<string>> SubscribeChannelTopicsAsync(string sessionId, string broadcasterId, CancellationToken ct)
    {
        var ids = new List<string>();
        string? chatSubId = await SubscribeSingleTopicAsync(sessionId, "channel.chat.message", "1", broadcasterId, ct).ConfigureAwait(false);
        if (chatSubId == null)
        {
            return ids;
        }
        if (!string.IsNullOrWhiteSpace(chatSubId))
        {
            ids.Add(chatSubId);
        }

        // Optional cost:0 community & moderation EventSub topics (non-fatal if unavailable).
        string[] optionalTopics =
        [
            "channel.chat.message_delete",
            "channel.chat.clear",
            "channel.chat.clear_user_messages",
            "channel.chat.notification"
        ];
        foreach (string topic in optionalTopics)
        {
            string? optId = await SubscribeSingleTopicAsync(sessionId, topic, "1", broadcasterId, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(optId))
            {
                ids.Add(optId);
            }
        }

        return ids;
    }

    private void DispatchNotificationEnvelope(string json)
    {
        string? subType = ExtractSubscriptionType(json);
        switch (subType)
        {
            case "channel.chat.message_delete":
            case "channel.chat.clear":
            case "channel.chat.clear_user_messages":
                TwitchChatModerationEvent? modEvt = ParseModerationEvent(subType, json);
                if (modEvt != null)
                {
                    ModerationReceived?.Invoke(this, modEvt);
                }
                break;

            case "channel.chat.notification":
                TwitchChatMessage? notifMsg = ParseChatNotificationEvent(json, _badgeMap, _emoteMap, _isDarkTheme);
                if (notifMsg != null && TryMarkMessageSeen(notifMsg.MessageId))
                {
                    EnrichMessageFragments(notifMsg);
                    MessageReceived?.Invoke(this, notifMsg);
                }
                break;

            default:
                TwitchChatMessage? msg = ParseNotificationMessage(json, _badgeMap, _emoteMap, _isDarkTheme);
                if (msg != null && TryMarkMessageSeen(msg.MessageId))
                {
                    EnrichMessageFragments(msg);
                    MessageReceived?.Invoke(this, msg);
                }
                break;
        }
    }

    private void EnrichMessageFragments(TwitchChatMessage msg)
    {
        if (!_cheermoteMap.IsEmpty)
        {
            foreach (TwitchChatFragment frag in msg.Fragments)
            {
                if (frag.Kind == TwitchChatFragmentKind.Cheermote && string.IsNullOrWhiteSpace(frag.EmoteImageUrl))
                {
                    ReadOnlySpan<char> span = frag.Text.AsSpan();
                    int len = 0;
                    while (len < span.Length && char.IsLetter(span[len])) len++;
                    if (len > 0)
                    {
                        string prefix = span[..len].ToString().ToLowerInvariant();
                        if (_cheermoteMap.TryGetValue(prefix, out string? url))
                        {
                            frag.EmoteImageUrl = url;
                        }
                    }
                }
            }
        }
        if (!_thirdPartyEmoteMap.IsEmpty)
        {
            ExpandThirdPartyEmotes(msg, _thirdPartyEmoteMap);
        }
    }

    internal static string? ExtractSubscriptionType(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("metadata", out JsonElement meta) &&
                meta.TryGetProperty("subscription_type", out JsonElement st))
            {
                return st.GetString();
            }
        }
        catch
        {
            // Ignore malformed envelope
        }
        return null;
    }

    internal static TwitchChatModerationEvent? ParseModerationEvent(string subscriptionType, string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("payload", out JsonElement payload) ||
                !payload.TryGetProperty("event", out JsonElement evt))
            {
                return null;
            }

            return subscriptionType switch
            {
                "channel.chat.message_delete" when evt.TryGetProperty("message_id", out JsonElement mi) && !string.IsNullOrWhiteSpace(mi.GetString())
                    => new TwitchChatModerationEvent(TwitchChatModerationKind.MessageDeleted, MessageId: mi.GetString()),
                "channel.chat.clear"
                    => new TwitchChatModerationEvent(TwitchChatModerationKind.ChatCleared),
                "channel.chat.clear_user_messages" when evt.TryGetProperty("target_user_id", out JsonElement ti) && !string.IsNullOrWhiteSpace(ti.GetString())
                    => new TwitchChatModerationEvent(TwitchChatModerationKind.UserMessagesCleared, TargetUserId: ti.GetString()),
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    internal static TwitchChatMessage? ParseChatNotificationEvent(
        string json,
        IReadOnlyDictionary<string, TwitchBadgeInfo>? badgeMap = null,
        IReadOnlyDictionary<string, string>? emoteMap = null,
        bool isDarkTheme = true)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("payload", out JsonElement payload) ||
                !payload.TryGetProperty("event", out JsonElement evt))
            {
                return null;
            }

            string msgId = evt.TryGetProperty("message_id", out JsonElement mi) ? mi.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
            string noticeType = evt.TryGetProperty("notice_type", out JsonElement nt) ? nt.GetString() ?? "announcement" : "announcement";
            string sysMessage = evt.TryGetProperty("system_message", out JsonElement sm) ? sm.GetString() ?? string.Empty : string.Empty;
            string chatterName = evt.TryGetProperty("chatter_user_name", out JsonElement cn) ? cn.GetString() ?? string.Empty : string.Empty;
            string chatterLogin = evt.TryGetProperty("chatter_user_login", out JsonElement cl) ? cl.GetString() ?? string.Empty : string.Empty;
            string color = evt.TryGetProperty("color", out JsonElement col) && col.ValueKind == JsonValueKind.String ? col.GetString() ?? "#9146FF" : "#9146FF";

            string accentHex = "#9146FF";
            string categoryLabel = noticeType switch
            {
                "sub" or "shared_chat_sub" => "SUBSCRIPTION",
                "resub" or "shared_chat_resub" => "RESUB",
                "sub_gift" or "shared_chat_sub_gift" => "GIFT SUB",
                "community_sub_gift" or "shared_chat_community_sub_gift" => "COMMUNITY GIFT",
                "raid" or "shared_chat_raid" => "RAID",
                "watch_streak" => "WATCH STREAK",
                "announcement" or "shared_chat_announcement" => "ANNOUNCEMENT",
                "cheer" => "CHEER",
                "bits_badge_tier" => "BITS BADGE",
                "charity_donation" => "CHARITY",
                "pay_it_forward" or "shared_chat_pay_it_forward" => "PAY IT FORWARD",
                "gift_paid_upgrade" or "shared_chat_gift_paid_upgrade" => "GIFT UPGRADE",
                "prime_paid_upgrade" or "shared_chat_prime_paid_upgrade" => "PRIME UPGRADE",
                _ => "NOTICE"
            };

            if (noticeType == "announcement" &&
                evt.TryGetProperty("announcement", out JsonElement annElem) &&
                annElem.TryGetProperty("color", out JsonElement annColor))
            {
                accentHex = (annColor.GetString()?.ToLowerInvariant()) switch
                {
                    "blue" => "#3B82F6",
                    "green" => "#10B981",
                    "orange" => "#F59E0B",
                    _ => "#9146FF"
                };
            }

            var message = new TwitchChatMessage
            {
                MessageId = msgId,
                ChatterUserLogin = chatterLogin,
                ChatterUserName = string.IsNullOrWhiteSpace(chatterName) ? "Twitch" : chatterName,
                ColorHex = string.IsNullOrWhiteSpace(color) ? accentHex : color,
                IsNotification = true,
                NotificationCategory = noticeType,
                SystemTitle = !string.IsNullOrWhiteSpace(sysMessage) ? sysMessage : categoryLabel,
                AccentColorHex = accentHex,
                Timestamp = DateTimeOffset.Now
            };

            if (evt.TryGetProperty("badges", out JsonElement badgesElem) && badgesElem.ValueKind == JsonValueKind.Array)
            {
                ParseBadgesIntoMessage(badgesElem, badgeMap, message);
            }

            if (evt.TryGetProperty("message", out JsonElement msgElem))
            {
                ParseMessageBodyIntoMessage(msgElem, emoteMap, isDarkTheme, message);
            }

            return message;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> SubscribeSingleTopicAsync(
        string sessionId,
        string topicType,
        string version,
        string broadcasterId,
        CancellationToken ct)
    {
        string clientId = _authService.GetEffectiveClientId();
        string? token = await _authService.GetValidAccessTokenAsync(false, ct).ConfigureAwait(false);
        string? userId = _authService.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        string bodyJson = JsonSerializer.Serialize(new
        {
            type = topicType,
            version,
            condition = new
            {
                broadcaster_user_id = broadcasterId,
                user_id = userId
            },
            transport = new
            {
                method = "websocket",
                session_id = sessionId
            }
        });

        using HttpResponseMessage? res = await SendAuthorizedWith401RetryAsync(
            () => new HttpRequestMessage(HttpMethod.Post, SubscriptionsUrl)
            {
                Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
            },
            clientId,
            token,
            ct).ConfigureAwait(false);

        if (res == null || !res.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine($"[TwitchChatService] EventSub subscribe ({topicType}) failed: {(res != null ? (int)res.StatusCode : 0)}");
            return null;
        }

        string respBody = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(respBody);
            if (doc.RootElement.TryGetProperty("data", out JsonElement data) &&
                data.ValueKind == JsonValueKind.Array &&
                data.GetArrayLength() > 0 &&
                data[0].TryGetProperty("id", out JsonElement idElem))
            {
                return idElem.GetString();
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return string.Empty;
    }

    private async Task TryDeleteSubscriptionAsync(string subscriptionId)
    {
        try
        {
            string clientId = _authService.GetEffectiveClientId();
            string? token = await _authService.GetValidAccessTokenAsync(false, CancellationToken.None).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(token))
            {
                return;
            }

            using HttpResponseMessage? _ = await SendAuthorizedWith401RetryAsync(
                () => new HttpRequestMessage(HttpMethod.Delete, $"{SubscriptionsUrl}?id={Uri.EscapeDataString(subscriptionId)}"),
                clientId,
                token,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static async Task<string?> ReceiveFullTextMessageAsync(
        ClientWebSocket ws,
        byte[] buffer,
        CancellationToken ct)
    {
        var writer = new System.Buffers.ArrayBufferWriter<byte>(Math.Max(1024, buffer.Length));
        while (true)
        {
            WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (result.Count > 0)
            {
                var span = writer.GetSpan(result.Count);
                buffer.AsSpan(0, result.Count).CopyTo(span);
                writer.Advance(result.Count);
            }
            if (result.EndOfMessage)
            {
                break;
            }
        }

        return Encoding.UTF8.GetString(writer.WrittenSpan);
    }

    internal static (string? MessageType, string? ReconnectUrl, int? KeepaliveSeconds) InspectEnvelope(JsonDocument doc)
    {
        string? type = null;
        string? reconnect = null;
        int? keepalive = null;

        if (doc.RootElement.TryGetProperty("metadata", out JsonElement meta) &&
            meta.TryGetProperty("message_type", out JsonElement mt))
        {
            type = mt.GetString();
        }
        if (doc.RootElement.TryGetProperty("payload", out JsonElement payload) &&
            payload.TryGetProperty("session", out JsonElement session))
        {
            if (session.TryGetProperty("reconnect_url", out JsonElement ru) && ru.ValueKind == JsonValueKind.String)
            {
                reconnect = ru.GetString();
            }
            if (session.TryGetProperty("keepalive_timeout_seconds", out JsonElement ka) && ka.TryGetInt32(out int kaVal))
            {
                keepalive = kaVal;
            }
        }
        return (type, reconnect, keepalive);
    }

    private static string? ExtractSessionId(JsonDocument doc)
    {
        if (doc.RootElement.TryGetProperty("payload", out JsonElement payload) &&
            payload.TryGetProperty("session", out JsonElement session) &&
            session.TryGetProperty("id", out JsonElement idEl))
        {
            return idEl.GetString();
        }
        return null;
    }

    internal static (string? MessageType, string? ReconnectUrl, int? KeepaliveSeconds) InspectEnvelope(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return InspectEnvelope(doc);
        }
        catch
        {
            return (null, null, null);
        }
    }

    internal static string? ExtractSessionId(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("payload", out JsonElement payload) &&
                payload.TryGetProperty("session", out JsonElement session) &&
                session.TryGetProperty("id", out JsonElement id))
            {
                return id.GetString();
            }
        }
        catch
        {
            // Ignore malformed payload
        }
        return null;
    }

    internal static TwitchChatMessage? ParseNotificationMessage(
        string json,
        IReadOnlyDictionary<string, TwitchBadgeInfo>? badgeMap = null,
        IReadOnlyDictionary<string, string>? emoteMap = null,
        bool isDarkTheme = true)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("payload", out JsonElement payload) ||
                !payload.TryGetProperty("event", out JsonElement evt))
            {
                return null;
            }

            string msgId = evt.TryGetProperty("message_id", out JsonElement mi) ? mi.GetString() ?? string.Empty : string.Empty;
            string chatterId = evt.TryGetProperty("chatter_user_id", out JsonElement cid) ? cid.GetString() ?? string.Empty : string.Empty;
            string chatterLogin = evt.TryGetProperty("chatter_user_login", out JsonElement cl) ? cl.GetString() ?? string.Empty : string.Empty;
            string chatterName = evt.TryGetProperty("chatter_user_name", out JsonElement cn) ? cn.GetString() ?? chatterLogin : chatterLogin;
            string color = evt.TryGetProperty("color", out JsonElement col) && col.ValueKind == JsonValueKind.String
                ? col.GetString() ?? "#9146FF"
                : "#9146FF";
            if (string.IsNullOrWhiteSpace(color)) color = "#9146FF";

            var message = new TwitchChatMessage
            {
                MessageId = msgId,
                ChatterUserId = chatterId,
                ChatterUserLogin = chatterLogin,
                ChatterUserName = chatterName,
                ColorHex = color,
                Timestamp = DateTimeOffset.Now
            };

            if (evt.TryGetProperty("reply", out JsonElement replyElem) && replyElem.ValueKind == JsonValueKind.Object)
            {
                message.ReplyParentMessageId = replyElem.TryGetProperty("parent_message_id", out JsonElement pid) ? pid.GetString() : null;
                message.ReplyParentUserName = replyElem.TryGetProperty("parent_user_name", out JsonElement pun) ? pun.GetString() : null;
                message.ReplyParentText = replyElem.TryGetProperty("parent_message_body", out JsonElement pmb) ? pmb.GetString() : null;
            }

            if (evt.TryGetProperty("badges", out JsonElement badgesElem) && badgesElem.ValueKind == JsonValueKind.Array)
            {
                ParseBadgesIntoMessage(badgesElem, badgeMap, message);
            }

            if (evt.TryGetProperty("message", out JsonElement msgElem))
            {
                ParseMessageBodyIntoMessage(msgElem, emoteMap, isDarkTheme, message);
            }

            if (message.Fragments.Count == 0 && !string.IsNullOrEmpty(message.RawText))
            {
                AddTextWithLinks(message.Fragments, message.RawText);
            }

            return message;
        }
        catch
        {
            return null;
        }
    }

    private static void ParseBadgesIntoMessage(
        JsonElement badgesElem,
        IReadOnlyDictionary<string, TwitchBadgeInfo>? badgeMap,
        TwitchChatMessage message)
    {
        foreach (JsonElement b in badgesElem.EnumerateArray())
        {
            string setId = b.TryGetProperty("set_id", out JsonElement sid) ? sid.GetString() ?? string.Empty : string.Empty;
            string verId = b.TryGetProperty("id", out JsonElement vid) ? vid.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(setId)) continue;
            string key = $"{setId}/{verId}";
            string imgUrl = string.Empty;
            string title = setId;
            if (badgeMap != null && badgeMap.TryGetValue(key, out TwitchBadgeInfo? mapped))
            {
                imgUrl = mapped.ImageUrl;
                if (!string.IsNullOrWhiteSpace(mapped.Title))
                {
                    title = mapped.Title;
                }
            }
            message.Badges.Add(new TwitchChatBadgeRef
            {
                SetId = setId,
                VersionId = verId,
                ImageUrl = imgUrl,
                Title = title
            });
        }
    }

    private static void ParseMessageBodyIntoMessage(
        JsonElement msgElem,
        IReadOnlyDictionary<string, string>? emoteMap,
        bool isDarkTheme,
        TwitchChatMessage message)
    {
        message.RawText = msgElem.TryGetProperty("text", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
        if (!msgElem.TryGetProperty("fragments", out JsonElement frags) || frags.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement f in frags.EnumerateArray())
        {
            string fType = f.TryGetProperty("type", out JsonElement ft) ? ft.GetString() ?? "text" : "text";
            string fText = f.TryGetProperty("text", out JsonElement fx) ? fx.GetString() ?? string.Empty : string.Empty;

            if (string.Equals(fType, "emote", StringComparison.OrdinalIgnoreCase) &&
                f.TryGetProperty("emote", out JsonElement emoteElem) &&
                emoteElem.TryGetProperty("id", out JsonElement eid))
            {
                string emoteId = eid.GetString() ?? string.Empty;
                bool supportsAnimated = false;
                if (emoteElem.TryGetProperty("format", out JsonElement fmtArr) && fmtArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement fmt in fmtArr.EnumerateArray())
                    {
                        if (string.Equals(fmt.GetString(), "animated", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsAnimated = true;
                            break;
                        }
                    }
                }

                string emoteUrl = emoteMap != null && emoteMap.TryGetValue(emoteId, out string? mappedUrl)
                    ? mappedUrl
                    : (!string.IsNullOrWhiteSpace(emoteId)
                        ? TwitchUrlHelper.BuildEmoteUrl(emoteId, supportsAnimated ? "animated" : "static", isDarkTheme ? "dark" : "light", "2.0")
                        : string.Empty);

                message.Fragments.Add(new TwitchChatFragment
                {
                    Kind = TwitchChatFragmentKind.Emote,
                    Text = fText,
                    EmoteId = emoteId,
                    EmoteImageUrl = emoteUrl
                });
            }
            else if (string.Equals(fType, "mention", StringComparison.OrdinalIgnoreCase))
            {
                message.Fragments.Add(new TwitchChatFragment { Kind = TwitchChatFragmentKind.Mention, Text = fText });
            }
            else if (string.Equals(fType, "cheermote", StringComparison.OrdinalIgnoreCase))
            {
                message.Fragments.Add(new TwitchChatFragment { Kind = TwitchChatFragmentKind.Cheermote, Text = fText });
            }
            else
            {
                AddTextWithLinks(message.Fragments, fText);
            }
        }
    }

    private static void AddTextWithLinks(List<TwitchChatFragment> target, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        foreach (var (part, isLink) in TwitchUrlHelper.SplitTextWithHttpsLinks(text))
        {
            target.Add(new TwitchChatFragment
            {
                Kind = isLink ? TwitchChatFragmentKind.Link : TwitchChatFragmentKind.Text,
                Text = part
            });
        }
    }

    private void SetState(TwitchChatConnectionState state)
    {
        lock (_lifecycleLock)
        {
            _connectionState = state;
        }
        ConnectionStateChanged?.Invoke(this, state);
    }
}
