namespace LumiereMediaPlayer.Models;

public enum AppThemeBackdrop
{
    Mica = 0,
    MicaAlt = 1,
    Acrylic = 2,
    Solid = 3,
    Fluent = 4,
    CinematicAdaptive = 5,
    BackdropStudio = 6,
    Lumen = 7
}

public enum StudioNavRailStyle
{
    MicaAltTint = 0,
    Transparent = 1,
    Solid = 2
}

public enum StudioCanvasStyle
{
    SolidLayer = 0,
    Transparent = 1
}

public enum StudioTransportBarStyle
{
    FrostedAcrylic = 0,
    Transparent = 1,
    Solid = 2
}

public enum FullscreenControlsScheme
{
    Acrylic = 0,
    Transparent = 1,
    Lumen = 2       // canonical pure-zero Clear Lumen (formerly Win2D / Glassy / Liquid)
}

public enum LumenStylePreset
{
    Crystal = 0,
    Balanced = 1,
    Frosted = 2
}

public enum LumenBackgroundMode
{
    Acrylic = 0,           // Default: native Windows DesktopAcrylicBackdrop (blurred live apps behind window)
    Desktop = 1,           // Wallpaper-mapped optical Lumen refraction behind the entire window
    LiveDesktop = 2,       // Opt-in DXGI Desktop Duplication live refraction (+ WDA_EXCLUDEFROMCAPTURE)
    Mica = 3,              // Native Windows 11 MicaBackdrop (Base)
    MicaAlt = 4,           // Native Windows 11 MicaBackdrop (BaseAlt)
    Fluent = 5,            // MicaAlt Layer 0 shell + Fluent 2 Layer 1 workspace canvas
    Solid = 6,             // Opaque matte Dark (#202020) / Light (#F3F3F3) base with DWMSBT_NONE
    CinematicAdaptive = 7  // Mica Base when idle, auto-dimming dark cinema room during video playback
}
