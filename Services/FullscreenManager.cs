using System;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Service coordinating fullscreen state and dispatching transitions through <see cref="IShellChromeService"/>.
/// </summary>
public class FullscreenManager : IFullscreenManager
{
    private bool _isStreamingFullScreen;

    private static IShellChromeService? ShellChrome =>
        App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService;

    public bool IsFullScreen => ShellChrome?.IsFullscreenPresenter == true;

    public PresentationMode CurrentMode => ShellChrome?.CurrentPresentationMode ?? PresentationMode.Windowed;

    public bool IsStreamingFullScreen
    {
        get => _isStreamingFullScreen;
        set
        {
            if (_isStreamingFullScreen != value)
            {
                _isStreamingFullScreen = value;
                FullscreenChanged?.Invoke(this, value);
            }
        }
    }

    public event EventHandler<bool>? FullscreenChanged;

    public void ToggleFullscreen() => ShellChrome?.ToggleFullscreen();

    public void SetFullScreenMode(bool isFullScreen) => ShellChrome?.SetFullScreenMode(isFullScreen);

    public void NotifyStateChanged(bool isFullScreen)
    {
        FullscreenChanged?.Invoke(this, isFullScreen);
    }
}
