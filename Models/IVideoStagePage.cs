using System;
using Microsoft.UI.Xaml.Controls;

namespace LumiereMediaPlayer.Models;

/// <summary>
/// Implemented by pages capable of hosting GlobalVideoPlayer directly on screen.
/// </summary>
public interface IVideoStagePage
{
    bool IsHostingVideoOnScreen { get; }
    bool IsNavigatedFrom { get; }
    Panel? GetVideoHostPanel();
    void EnsurePlayerDocked();
    event EventHandler? VideoPlayerHostLayoutChanged;
}
