namespace LumiereMediaPlayer.Models;

/// <summary>
/// Specifies the display orientation and aspect ratio of media cards across the application.
/// </summary>
public enum CardOrientation
{
    /// <summary>
    /// Vertical portrait poster cards (2:3 aspect ratio, 150x225px), ideal for traditional movie cover browsing.
    /// </summary>
    Vertical = 0,

    /// <summary>
    /// Horizontal widescreen cards (16:9 aspect ratio, 280x158px), ideal for cinematic backdrops and modern streaming layouts.
    /// </summary>
    Horizontal = 1
}
