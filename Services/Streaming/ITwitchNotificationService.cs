using System;
using System.Threading;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Services.Streaming;

public interface ITwitchNotificationService
{
    event EventHandler<string>? ChannelActivationRequested;

    void Start();
    void Stop();
    Task<int> CheckOnceAsync(CancellationToken cancellationToken = default);
}
