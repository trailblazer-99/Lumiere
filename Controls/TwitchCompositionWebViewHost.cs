using System;
using Microsoft.UI.Xaml;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Twitch-scoped alias over the shared <see cref="CompositionWebViewHost"/> preserving
/// existing window class name and <c>[TwitchDComp]</c> diagnostic tag.
/// </summary>
internal sealed class TwitchCompositionWebViewHost : CompositionWebViewHost
{
    public TwitchCompositionWebViewHost(FrameworkElement hostElement, IntPtr parentHwnd)
        : base(hostElement, parentHwnd, "LumiereTwitchDCompHost", "TwitchDComp")
    {
    }
}
