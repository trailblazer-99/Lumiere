using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;

namespace LumiereMediaPlayer.Helpers
{
    /// <summary>
    /// Shared WebView2 environment cache, viewport configuration, and navigation guards
    /// for full-bleed embedded streaming pages (YouTube and Twitch).
    /// </summary>
    internal static class StreamingWebViewHelper
    {
        private static readonly Lock s_envLock = new();
        private static Task<CoreWebView2Environment>? s_sharedEnvTask;

        public static bool IsDarkTheme() =>
            (AppServices.Settings?.Current?.Theme ?? AppThemeOption.Default) switch
            {
                AppThemeOption.Light => false,
                AppThemeOption.Dark => true,
                _ => Application.Current.RequestedTheme == ApplicationTheme.Dark
            };

        public static Task<CoreWebView2Environment> GetOrCreateEnvironmentAsync()
        {
            lock (s_envLock)
            {
                if (s_sharedEnvTask != null && !s_sharedEnvTask.IsFaulted && !s_sharedEnvTask.IsCanceled)
                {
                    return s_sharedEnvTask;
                }

                string userDataFolder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "WebView2Data");
                s_sharedEnvTask = CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, null).AsTask();
                return s_sharedEnvTask;
            }
        }

        public static WebView2 CreateHostControl(bool isDark) => new()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            MinWidth = 0,
            MinHeight = 0,
            DefaultBackgroundColor = isDark
                ? Color.FromArgb(255, 15, 15, 15)
                : Color.FromArgb(255, 248, 248, 248)
        };

        public static void ConfigureCoreWebView2(CoreWebView2 coreWebView, bool isDark)
        {
            coreWebView.Profile.PreferredColorScheme = isDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;

            try
            {
                coreWebView.Settings.IsStatusBarEnabled = false;
                coreWebView.Settings.IsSwipeNavigationEnabled = false;
            }
            catch
            {
            }
        }

        /// <summary>
        /// Single-page apps like Twitch and YouTube routinely abort preflight or redirect requests
        /// during initial hydration; treat those cancellations as non-fatal so ErrorOverlay does not flash.
        /// </summary>
        public static bool IsBenignNavigationCancellation(CoreWebView2WebErrorStatus status) =>
            status == CoreWebView2WebErrorStatus.OperationCanceled ||
            status == CoreWebView2WebErrorStatus.ConnectionAborted;

        public static bool ShouldExitFullscreenOnDispose()
        {
            MainWindow? mainWindow = App.MainWindowInstance;
            if (mainWindow == null)
            {
                return false;
            }

            if (mainWindow.IsStreamingFullScreen || mainWindow.IsFullscreenVideoActive)
            {
                return true;
            }

            return mainWindow.AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        }

        /// <summary>
        /// Swaps a Twitch navigation <see cref="PathIcon"/> between the outline controller (inactive)
        /// and solid brand-filled controller (active) using cached per-icon geometries.
        /// </summary>
        public static void UpdateTwitchControllerIcon(
            PathIcon? icon,
            bool isActive,
            Brush brandBrush,
            ref PathGeometry? outlineCache,
            ref PathGeometry? filledCache)
        {
            if (icon == null)
            {
                return;
            }

            PathGeometry targetGeometry = isActive
                ? (filledCache ??= CreateTwitchControllerGeometry(isFilled: true))
                : (outlineCache ??= CreateTwitchControllerGeometry(isFilled: false));

            if (!ReferenceEquals(icon.Data, targetGeometry))
            {
                icon.Data = targetGeometry;
            }

            if (!ReferenceEquals(icon.Foreground, brandBrush))
            {
                icon.Foreground = brandBrush;
            }
        }

        /// <summary>
        /// Builds the 16x11 game-controller geometry matching Segoe Fluent Icons U+E7FC, either as a
        /// hollow 1px outline or as a solid filled silhouette with carved D-pad and button cutouts.
        /// </summary>
        internal static PathGeometry CreateTwitchControllerGeometry(bool isFilled)
        {
            PathGeometry geometry = new()
            {
                FillRule = FillRule.EvenOdd
            };

            AddPillFigure(geometry.Figures, 0.0, 0.0, 16.0, 11.0, 5.5);
            if (!isFilled)
            {
                AddPillFigure(geometry.Figures, 1.0, 1.0, 15.0, 10.0, 4.5);
            }

            geometry.Figures.Add(CreateDpadFigure());
            geometry.Figures.Add(CreateCircleFigure(12.0, 4.0, 1.0));
            geometry.Figures.Add(CreateCircleFigure(10.0, 7.0, 1.0));
            return geometry;
        }

        private static void AddPillFigure(
            PathFigureCollection figures,
            double left,
            double top,
            double right,
            double bottom,
            double radius)
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(left + radius, top),
                IsClosed = true,
                IsFilled = true
            };

            figure.Segments.Add(CreateLineSegment(right - radius, top));
            figure.Segments.Add(CreateArcSegment(right - radius, bottom, radius));
            figure.Segments.Add(CreateLineSegment(left + radius, bottom));
            figure.Segments.Add(CreateArcSegment(left + radius, top, radius));
            figures.Add(figure);
        }

        private static PathFigure CreateDpadFigure()
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(5.0, 3.5),
                IsClosed = true,
                IsFilled = true
            };

            (double x, double y, bool isArc)[] steps =
            [
                (5.0, 5.0, false),
                (6.5, 5.0, false),
                (6.5, 6.0, true),
                (5.0, 6.0, false),
                (5.0, 7.5, false),
                (4.0, 7.5, true),
                (4.0, 6.0, false),
                (2.5, 6.0, false),
                (2.5, 5.0, true),
                (4.0, 5.0, false),
                (4.0, 3.5, false),
                (5.0, 3.5, true)
            ];

            foreach ((double x, double y, bool isArc) in steps)
            {
                figure.Segments.Add(isArc ? CreateArcSegment(x, y, 0.5) : CreateLineSegment(x, y));
            }

            return figure;
        }

        private static PathFigure CreateCircleFigure(double cx, double cy, double radius)
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(cx + radius, cy),
                IsClosed = true,
                IsFilled = true
            };

            figure.Segments.Add(CreateArcSegment(cx - radius, cy, radius));
            figure.Segments.Add(CreateArcSegment(cx + radius, cy, radius));
            return figure;
        }

        private static LineSegment CreateLineSegment(double x, double y) => new()
        {
            Point = new Point(x, y)
        };

        private static ArcSegment CreateArcSegment(double x, double y, double radius) => new()
        {
            Point = new Point(x, y),
            Size = new Size(radius, radius),
            RotationAngle = 0.0,
            IsLargeArc = false,
            SweepDirection = SweepDirection.Clockwise
        };
    }
}
