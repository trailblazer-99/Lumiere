using System;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public interface ITwitchChatService
{
    event EventHandler<TwitchChatMessage>? MessageReceived;
    event EventHandler<TwitchChatModerationEvent>? ModerationReceived;
    event EventHandler<TwitchChatConnectionState>? ConnectionStateChanged;
    event EventHandler<string>? NoticeReceived;

    TwitchChatConnectionState ConnectionState { get; }
    string? ActiveBroadcasterId { get; }

    Task ConnectToChannelAsync(string broadcasterId, string broadcasterLogin, bool isDarkTheme = true, CancellationToken cancellationToken = default);
    Task DisconnectAsync();
    Task<(bool Success, string ErrorMessage)> SendMessageAsync(
        string broadcasterId,
        string message,
        string? replyParentMessageId = null,
        CancellationToken cancellationToken = default);
}
