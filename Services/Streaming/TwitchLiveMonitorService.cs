using System;
using System.Collections.Generic;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace LumiereMediaPlayer.Services.Streaming;

/// <summary>
/// Opt-in background Go-Live monitor polling GET /helix/streams/followed while Lumière is running.
/// Silently seeds active streams on first tick so app launch never spams notifications.
/// </summary>
public sealed class TwitchLiveMonitorService : ITwitchNotificationService, IDisposable
{
    public const int MaxToastsPerPoll = 3;

    private readonly ITwitchAuthService _authService;
    private readonly ITwitchService _twitchService;
    private readonly ISettingsService _settingsService;
    private readonly IShellNotificationService _shellNotification;
    private readonly ITwitchLocalStore? _localStore;
    private readonly Func<string, string, string, string, bool>? _customToastEmitter;
    private readonly Lock _sync = new();
    private readonly HashSet<string> _knownLiveStreamIds = new(StringComparer.Ordinal);

    private CancellationTokenSource? _loopCts;
    private bool _seeded;

    public event EventHandler<string>? ChannelActivationRequested;

    public TwitchLiveMonitorService(
        ITwitchAuthService authService,
        ITwitchService twitchService,
        ISettingsService settingsService,
        IShellNotificationService shellNotification,
        Func<string, string, string, string, bool>? customToastEmitter = null,
        ITwitchLocalStore? localStore = null)
    {
        _authService = authService;
        _twitchService = twitchService;
        _settingsService = settingsService;
        _shellNotification = shellNotification;
        _customToastEmitter = customToastEmitter;
        _localStore = localStore;
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_loopCts != null) return;
            _loopCts = new CancellationTokenSource();
            CancellationToken ct = _loopCts.Token;
            _ = Task.Run(() => RunLoopAsync(ct), CancellationToken.None);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _loopCts;
            _loopCts = null;
        }
        if (cts != null)
        {
            try { cts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            cts.Dispose();
        }
    }

    public async Task<int> CheckOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!(_settingsService.Current?.TwitchGoLiveNotificationsEnabled ?? false))
        {
            ResetSeed();
            return 0;
        }

        if (!_authService.IsSignedIn || string.IsNullOrWhiteSpace(_authService.CurrentUser?.Id))
        {
            ResetSeed();
            return 0;
        }

        TwitchHelixResponse<TwitchStreamItem> resp = await _twitchService
            .GetFollowedLiveStreamsAsync(_authService.CurrentUser.Id, null, 100, cancellationToken)
            .ConfigureAwait(false);

        List<TwitchStreamItem> newlyLive = [];
        lock (_sync)
        {
            if (!_seeded)
            {
                _seeded = true;
                _knownLiveStreamIds.Clear();
                foreach (TwitchStreamItem stream in resp.Data)
                {
                    if (!string.IsNullOrWhiteSpace(stream.Id))
                    {
                        _knownLiveStreamIds.Add(stream.Id);
                    }
                }
                return 0;
            }

            var currentIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (TwitchStreamItem stream in resp.Data)
            {
                if (string.IsNullOrWhiteSpace(stream.Id)) continue;
                currentIds.Add(stream.Id);
                if (!_knownLiveStreamIds.Contains(stream.Id))
                {
                    newlyLive.Add(stream);
                }
            }

            _knownLiveStreamIds.Clear();
            _knownLiveStreamIds.UnionWith(currentIds);
        }

        int emitted = 0;
        bool pinnedOnly = _settingsService.Current?.TwitchNotifyPinnedOnly == true;
        foreach (TwitchStreamItem stream in newlyLive)
        {
            if (emitted >= MaxToastsPerPoll) break;
            if (_localStore?.IsNotificationMuted(stream.UserLogin) == true) continue;
            if (pinnedOnly && _localStore?.IsPinned(stream.UserLogin) != true) continue;
            string title = $"{stream.UserName} went live";
            string body = string.IsNullOrWhiteSpace(stream.GameName) ? stream.Title : $"{stream.GameName} — {stream.Title}";
            EmitNotification(stream.UserLogin, title, body, stream.Title);
            emitted++;
        }

        return emitted;
    }

    public void Dispose() => Stop();

    private void ResetSeed()
    {
        lock (_sync)
        {
            _seeded = false;
            _knownLiveStreamIds.Clear();
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await CheckOnceAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                }

                int seconds = Math.Clamp(_settingsService.Current?.TwitchGoLivePollSeconds ?? 180, 120, 600);
                await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Clean exit on stop/shutdown
        }
    }

    private void EmitNotification(string login, string title, string body, string rawTitle)
    {
        if (_customToastEmitter != null)
        {
            _customToastEmitter(login, title, body, rawTitle);
            return;
        }

        if (PackageIdentityHelper.IsPackaged)
        {
            try
            {
                string safeTitle = SecurityElement.Escape(title) ?? title;
                string safeBody = SecurityElement.Escape(body) ?? body;
                string safeLaunch = SecurityElement.Escape($"lumiere-twitch:{login}") ?? $"lumiere-twitch:{login}";
                string xmlStr =
                    $"<toast launch=\"{safeLaunch}\">" +
                    $"<visual><binding template=\"ToastGeneric\">" +
                    $"<text>{safeTitle}</text>" +
                    $"<text>{safeBody}</text>" +
                    $"</binding></visual></toast>";

                var xml = new XmlDocument();
                xml.LoadXml(xmlStr);
                var toast = new ToastNotification(xml);
                toast.Activated += (_, _) => ChannelActivationRequested?.Invoke(this, login);
                ToastNotificationManager.CreateToastNotifier().Show(toast);
                return;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        App.DispatchToMainUiThread(() => _shellNotification.ShowBottomToast(title, body, "\uE7FC"));
    }
}
