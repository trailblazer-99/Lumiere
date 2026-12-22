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
    LiquidGlass = 7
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
    Glassy = 2       // formerly Win2D — integer value preserved for settings compatibility
}

public enum GlassyStylePreset
{
    PureCrystal = 0,
    Balanced = 1,
    Frosted = 2
}
