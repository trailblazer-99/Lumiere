using System;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Computes, clamps, restores, and persists MainWindow size, display coordinates,
/// maximized state, and pre-PiP bounds safely across multi-monitor transitions.
/// </summary>
internal static class WindowBoundsPersistenceService
{
    internal const int MinWidth = 320;
    internal const int MinHeight = 200;
    internal const int MaxWidth = 7680;
    internal const int MaxHeight = 4320;
    internal const int DefaultWidth = 1200;
    internal const int DefaultHeight = 800;

    internal readonly record struct RestoredBoundsPlan(int Width, int Height, int? X, int? Y);

    /// <summary>
    /// Pure bounds calculator validating persisted dimensions and centering on primary work area
    /// when saved coordinates fall outside any active display.
    /// </summary>
    internal static RestoredBoundsPlan ComputeInitialBounds(
        AppSettings settings,
        bool hasSavedDisplayAtPoint,
        RectInt32? primaryWorkArea)
    {
        ArgumentNullException.ThrowIfNull(settings);

        int width = (int)settings.WindowWidth;
        int height = (int)settings.WindowHeight;
        if (width < MinWidth || height < MinHeight)
        {
            width = DefaultWidth;
            height = DefaultHeight;
        }

        width = Math.Clamp(width, MinWidth, MaxWidth);
        height = Math.Clamp(height, MinHeight, MaxHeight);

        int? posX = null;
        int? posY = null;
        if (settings.WindowPositionX != -1 && settings.WindowPositionY != -1 && hasSavedDisplayAtPoint)
        {
            posX = settings.WindowPositionX;
            posY = settings.WindowPositionY;
        }
        else if (primaryWorkArea is { } primary)
        {
            posX = primary.X + (primary.Width - width) / 2;
            posY = primary.Y + (primary.Height - height) / 2;
        }

        return new RestoredBoundsPlan(width, height, posX, posY);
    }

    internal static void RestoreWindowBounds(
        AppWindow? appWindow,
        nint windowHandle,
        AppSettings settings,
        Action<nint>? applySharpCorners = null)
    {
        try
        {
            var overlappedPresenter = appWindow?.Presenter as OverlappedPresenter;
            if (settings.WindowIsMaximized && overlappedPresenter != null)
            {
                overlappedPresenter.Maximize();
                return;
            }

            bool hasDisplayAtSavedPoint = false;
            if (settings.WindowPositionX != -1 && settings.WindowPositionY != -1)
            {
                var pt = new PointInt32(settings.WindowPositionX, settings.WindowPositionY);
                hasDisplayAtSavedPoint = DisplayArea.GetFromPoint(pt, DisplayAreaFallback.None) != null;
            }

            RectInt32? primaryWorkArea = DisplayArea.Primary?.WorkArea;
            var plan = ComputeInitialBounds(settings, hasDisplayAtSavedPoint, primaryWorkArea);

            if (plan.X.HasValue && plan.Y.HasValue)
            {
                appWindow?.MoveAndResize(new RectInt32(plan.X.Value, plan.Y.Value, plan.Width, plan.Height));
            }
            else
            {
                appWindow?.Resize(new SizeInt32(plan.Width, plan.Height));
            }

            if (windowHandle != IntPtr.Zero && Environment.OSVersion.Version.Build >= 22000)
            {
                applySharpCorners?.Invoke(windowHandle);
            }
        }
        catch (Exception)
        {
        }
    }

    internal static void SaveWindowBounds(
        AppWindow? appWindow,
        AppSettings settings,
        bool isRestoringBounds,
        bool isClosingAnimated,
        SizeInt32? prePipWindowSize,
        PointInt32? prePipWindowPosition,
        bool wasMaximizedBeforePip,
        bool isHwndMinimized,
        bool isHwndMaximized,
        Action saveImmediate)
    {
        try
        {
            if (isRestoringBounds || isClosingAnimated || appWindow == null || appWindow.Presenter == null)
            {
                return;
            }

            if (appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                return;
            }

            if (appWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
            {
                if (prePipWindowSize is { Width: >= 400, Height: >= 300 } savedSize)
                {
                    settings.WindowWidth = savedSize.Width;
                    settings.WindowHeight = savedSize.Height;
                    if (prePipWindowPosition is { } savedPos)
                    {
                        settings.WindowPositionX = savedPos.X;
                        settings.WindowPositionY = savedPos.Y;
                    }
                    settings.WindowIsMaximized = wasMaximizedBeforePip;
                    saveImmediate();
                }
                return;
            }

            if (appWindow.Presenter is OverlappedPresenter overlappedPresenter &&
                overlappedPresenter.State != OverlappedPresenterState.Minimized &&
                !isHwndMinimized)
            {
                bool isMaximized = overlappedPresenter.State == OverlappedPresenterState.Maximized || isHwndMaximized;
                settings.WindowIsMaximized = isMaximized;
                if (!isMaximized &&
                    overlappedPresenter.State == OverlappedPresenterState.Restored &&
                    appWindow.Size.Width >= MinWidth &&
                    appWindow.Size.Height >= MinHeight)
                {
                    settings.WindowWidth = appWindow.Size.Width;
                    settings.WindowHeight = appWindow.Size.Height;
                    settings.WindowPositionX = appWindow.Position.X;
                    settings.WindowPositionY = appWindow.Position.Y;
                }
                saveImmediate();
            }
        }
        catch (Exception)
        {
        }
    }
}
