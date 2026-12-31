using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Shell notification surface (toasts and update badges) decoupled from <c>MainWindow</c>.
/// </summary>
public interface IShellNotificationService
{
    void ShowBottomToast(string title, string? subtitle = null, string glyph = "\ue73e");
    void ShowUpdateNotification(AppUpdateInfo info);
    void ClearUpdateNotification();
}
