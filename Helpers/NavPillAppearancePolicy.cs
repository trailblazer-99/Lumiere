using System;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure, UI-independent optical wash calculator for Glassy Option A navigation item pills.
/// Extracted from <c>MainWindow.UpdateSingleNavItemPill</c> so contrast and alpha bounds
/// can be unit-tested without mounting WinUI visual trees.
/// </summary>
public static class NavPillAppearancePolicy
{
    public readonly record struct PillWashColors(
        byte TopA,
        byte TopR,
        byte TopG,
        byte TopB,
        byte BottomA,
        byte BottomR,
        byte BottomG,
        byte BottomB);

    public static PillWashColors ComputeWash(
        bool isSelected,
        bool isLightUi,
        double passThroughFactor,
        double sheenFactor)
    {
        double density = Math.Pow(Math.Clamp(1.0 - passThroughFactor, 0.0, 1.0), 1.35);
        byte baseSelected = isSelected ? (byte)18 : (byte)10;
        byte washAlpha = (byte)Math.Clamp(
            Math.Round((isSelected ? 78.0 : 48.0) * density + 24.0 * sheenFactor + (density < 0.05 && sheenFactor < 0.05 ? baseSelected : 0.0)),
            0,
            112);

        byte topA = isLightUi
            ? (byte)Math.Min(120, washAlpha + 22)
            : (byte)Math.Min(110, washAlpha + 14);
        byte botA = (byte)(washAlpha / 2);

        return isLightUi
            ? new PillWashColors(topA, 255, 255, 255, botA, 236, 242, 252)
            : new PillWashColors(topA, 255, 255, 255, botA, 180, 195, 225);
    }
}
