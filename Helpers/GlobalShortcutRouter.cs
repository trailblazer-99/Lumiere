using Windows.System;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure, UI-independent keyboard shortcut router extracted from <c>MainWindow.OnRootGridKeyDown</c>.
/// Maps key gestures and presentation/focus state to high-level <see cref="ShortcutAction"/> values
/// so shortcut precedence can be unit-tested without mounting WinUI visual trees.
/// </summary>
public static class GlobalShortcutRouter
{
    public enum ShortcutAction
    {
        None = 0,
        NavigateBack,
        NavigateForward,
        TogglePip,
        SeekBackwardConfigured,
        SeekForwardConfigured,
        SeekForwardTenSeconds,
        IncrementalSeekBackward,
        IncrementalSeekForward,
        RestartTrack,
        ToggleMetadataOverlay,
        TriggerEqualizer,
        TriggerCastToDevice,
        OpenSettings,
        TogglePlayPause,
        ToggleMute,
        VolumeUp,
        VolumeDown,
        PreviousTrack,
        NextTrack,
        ToggleFullscreen,
        ExitStreamingFullscreen,
        ToggleEpisodeQueue,
        HandleEscape
    }

    public readonly record struct ShortcutContext(
        bool IsCtrlDown,
        bool IsShiftDown,
        bool IsAltDown,
        bool IsFullscreen,
        bool IsCompactOverlay,
        bool IsStreamingFullScreenWebView,
        bool IsInteractiveSpaceFocused,
        bool IsArrowNavigationFocused,
        bool HasCurrentTrack,
        bool IsVideoTrack,
        bool IsEpisodeQueueOpen);

    public static ShortcutAction Resolve(VirtualKey key, ShortcutContext ctx)
    {
        if (!ctx.IsCtrlDown && !ctx.IsAltDown && key == VirtualKey.Space && ctx.IsInteractiveSpaceFocused)
        {
            return ShortcutAction.None;
        }

        if (!ctx.IsCtrlDown && !ctx.IsAltDown &&
            key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down &&
            ctx.IsArrowNavigationFocused)
        {
            return ShortcutAction.None;
        }

        if (ctx.IsStreamingFullScreenWebView)
        {
            return key is VirtualKey.Escape or VirtualKey.F11
                ? ShortcutAction.ExitStreamingFullscreen
                : ShortcutAction.None;
        }

        if (ctx.IsAltDown)
        {
            if (ctx.IsCtrlDown)
            {
                return ShortcutAction.None;
            }

            return key switch
            {
                VirtualKey.Left => ShortcutAction.NavigateBack,
                VirtualKey.Right => ShortcutAction.NavigateForward,
                _ => ShortcutAction.None
            };
        }

        if (ctx.IsCtrlDown)
        {
            return key switch
            {
                VirtualKey.P => ShortcutAction.TogglePip,
                VirtualKey.Left => ShortcutAction.SeekBackwardConfigured,
                VirtualKey.Right => ShortcutAction.SeekForwardConfigured,
                VirtualKey.R => ctx.HasCurrentTrack ? ShortcutAction.RestartTrack : ShortcutAction.None,
                VirtualKey.I => ShortcutAction.ToggleMetadataOverlay,
                VirtualKey.E => ctx.IsShiftDown ? ShortcutAction.TriggerEqualizer : ShortcutAction.None,
                VirtualKey.K => ShortcutAction.TriggerCastToDevice,
                (VirtualKey)188 => ShortcutAction.OpenSettings,
                _ => ShortcutAction.None
            };
        }

        return key switch
        {
            VirtualKey.Space or VirtualKey.K => ShortcutAction.TogglePlayPause,
            VirtualKey.M => ShortcutAction.ToggleMute,
            VirtualKey.Left => ctx.IsFullscreen
                ? ShortcutAction.IncrementalSeekBackward
                : ShortcutAction.SeekBackwardConfigured,
            VirtualKey.Right => ctx.IsFullscreen
                ? ShortcutAction.IncrementalSeekForward
                : ctx.IsCompactOverlay
                    ? ShortcutAction.SeekForwardTenSeconds
                    : ShortcutAction.SeekForwardConfigured,
            VirtualKey.J => ctx.IsFullscreen
                ? ShortcutAction.IncrementalSeekBackward
                : ShortcutAction.SeekBackwardConfigured,
            VirtualKey.L => ctx.IsFullscreen
                ? ShortcutAction.IncrementalSeekForward
                : ShortcutAction.SeekForwardConfigured,
            VirtualKey.Up => ShortcutAction.VolumeUp,
            VirtualKey.Down => ShortcutAction.VolumeDown,
            VirtualKey.P => ShortcutAction.PreviousTrack,
            VirtualKey.N => ShortcutAction.NextTrack,
            VirtualKey.F or VirtualKey.F11 => ShortcutAction.ToggleFullscreen,
            VirtualKey.GoBack => ShortcutAction.NavigateBack,
            VirtualKey.GoForward => ShortcutAction.NavigateForward,
            VirtualKey.Q => (ctx.IsEpisodeQueueOpen || ctx.IsVideoTrack)
                ? ShortcutAction.ToggleEpisodeQueue
                : ShortcutAction.None,
            VirtualKey.Escape => ShortcutAction.HandleEscape,
            _ => ShortcutAction.None
        };
    }
}
