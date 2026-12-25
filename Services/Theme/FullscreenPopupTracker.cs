using System;
using System.Collections.Generic;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace LumiereMediaPlayer.Services.Theme;

/// <summary>
/// Tracks open fullscreen/windowed popups, coordinates composition layout watching,
/// and computes non-overlapping cascading submenu coordinates.
/// </summary>
internal static class FullscreenPopupTracker
{
    internal static readonly Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter> CachedParentMap = new();
    internal static readonly HashSet<MenuFlyoutPresenter> SettledSubMenuPresenters = new();
    internal static readonly Dictionary<MenuFlyoutPresenter, Rect> SettledMenuRects = new();
    internal static readonly HashSet<Control> StyledFullscreenPresenters = new();
    internal static readonly HashSet<Popup> OpenPopups = new();
    internal static readonly HashSet<FrameworkElement> HookedPopupRoots = new();
    internal static readonly Dictionary<Popup, int> PopupShiftCounts = new();

    internal static bool IsProcessingPopups;

    private static DispatcherQueueTimer? _fullscreenPopupWatcherTimer;
    internal static bool IsWatcherRunning => _fullscreenPopupWatcherTimer?.IsRunning == true;
    private static int _consecutiveEmptyPopupTicks;
    private static int _activeWatcherTicks;
    private static bool _isRenderingHooked;
    private static Action? _clearPendingShifts;

    internal static void RegisterPendingShiftClearCallback(Action clearCallback) =>
        _clearPendingShifts = clearCallback;

    public static void StartFullscreenPopupWatcherIfPopupsOpen()
    {
        if (ThemeHelper.ProcessFullscreenPopups())
        {
            StartFullscreenPopupWatcher();
        }
    }

    public static void StartFullscreenPopupWatcher()
    {
        DispatcherQueue? dispatcher = App.MainDispatcher ?? App.MainWindowContent?.DispatcherQueue;
        if (dispatcher == null)
        {
            return;
        }
        dispatcher.TryEnqueue(() =>
        {
            HookRenderingWatcher();
            if (_fullscreenPopupWatcherTimer == null)
            {
                _fullscreenPopupWatcherTimer = dispatcher.CreateTimer();
                _fullscreenPopupWatcherTimer.Interval = TimeSpan.FromMilliseconds(16);
                _fullscreenPopupWatcherTimer.Tick += OnFullscreenPopupWatcherTick;
            }
            _fullscreenPopupWatcherTimer.Interval = TimeSpan.FromMilliseconds(16);
            _consecutiveEmptyPopupTicks = 0;
            _activeWatcherTicks = 0;
            if (!_fullscreenPopupWatcherTimer.IsRunning)
            {
                _fullscreenPopupWatcherTimer.Start();
            }
            ThemeHelper.ProcessFullscreenPopups();
        });
    }

    public static void HookRenderingWatcher()
    {
        if (!_isRenderingHooked)
        {
            _isRenderingHooked = true;
            CompositionTarget.Rendering += OnCompositionTargetRendering;
        }
    }

    public static void UnhookRenderingWatcher()
    {
        if (_isRenderingHooked)
        {
            _isRenderingHooked = false;
            CompositionTarget.Rendering -= OnCompositionTargetRendering;
        }
    }

    private static void OnCompositionTargetRendering(object? sender, object e)
    {
        UnhookRenderingWatcher();
        ThemeHelper.ProcessFullscreenPopups();
    }

    public static void TrackPopupRoot(XamlRoot? xamlRoot, Popup popup)
    {
        try
        {
            FrameworkElement? target = xamlRoot?.Content as FrameworkElement
                                       ?? VisualTreeHelper.GetParent(popup) as FrameworkElement
                                       ?? popup.Child as FrameworkElement;
            if (target != null && HookedPopupRoots.Add(target))
            {
                target.LayoutUpdated += OnTrackedPopupRootLayoutUpdated;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ClearTrackedPopupRoots()
    {
        if (HookedPopupRoots.Count == 0)
        {
            return;
        }
        foreach (FrameworkElement popupRoot in HookedPopupRoots)
        {
            try
            {
                popupRoot.LayoutUpdated -= OnTrackedPopupRootLayoutUpdated;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        HookedPopupRoots.Clear();
    }

    public static void EnsureWatcherTimerRunning()
    {
        try
        {
            var dispatcher = App.MainDispatcher;
            if (dispatcher == null) return;
            if (_fullscreenPopupWatcherTimer == null)
            {
                _fullscreenPopupWatcherTimer = dispatcher.CreateTimer();
                _fullscreenPopupWatcherTimer.Interval = TimeSpan.FromMilliseconds(16);
                _fullscreenPopupWatcherTimer.Tick += OnFullscreenPopupWatcherTick;
            }
            _fullscreenPopupWatcherTimer.Interval = TimeSpan.FromMilliseconds(16);
            _consecutiveEmptyPopupTicks = 0;
            _activeWatcherTicks = 0;
            if (!_fullscreenPopupWatcherTimer.IsRunning)
            {
                _fullscreenPopupWatcherTimer.Start();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void StopWatcherTimerOnly()
    {
        UnhookRenderingWatcher();
        if (_fullscreenPopupWatcherTimer != null && _fullscreenPopupWatcherTimer.IsRunning)
        {
            _fullscreenPopupWatcherTimer.Stop();
        }
        _consecutiveEmptyPopupTicks = 0;
        _activeWatcherTicks = 0;
    }

    public static void StopFullscreenPopupWatcher()
    {
        StopWatcherTimerOnly();
        ClearTrackedPopupRoots();
        OpenPopups.Clear();
    }

    private static void OnTrackedPopupRootLayoutUpdated(object? sender, object e)
    {
        if (IsProcessingPopups || AreTrackedPopupsSettledFast())
        {
            return;
        }
        ThemeHelper.ProcessFullscreenPopups();
    }

    private static void OnFullscreenPopupWatcherTick(DispatcherQueueTimer sender, object args)
    {
        _activeWatcherTicks++;
        if (_activeWatcherTicks >= 25)
        {
            RevealUnsettledMenuPresenters();
            StopWatcherTimerOnly();
            return;
        }

        if (!ThemeHelper.ProcessFullscreenPopups())
        {
            _consecutiveEmptyPopupTicks++;
            if (_consecutiveEmptyPopupTicks >= 4)
            {
                StopFullscreenPopupWatcher();
            }
            else if (_fullscreenPopupWatcherTimer != null && _fullscreenPopupWatcherTimer.Interval.TotalMilliseconds < 120.0)
            {
                _fullscreenPopupWatcherTimer.Interval = TimeSpan.FromMilliseconds(120L);
            }
        }
        else
        {
            _consecutiveEmptyPopupTicks = 0;
            if (AreAllActivePresentersSettled())
            {
                StopWatcherTimerOnly();
            }
            else if (_fullscreenPopupWatcherTimer != null && _fullscreenPopupWatcherTimer.Interval.TotalMilliseconds != 100.0)
            {
                _fullscreenPopupWatcherTimer.Interval = TimeSpan.FromMilliseconds(100L);
            }
        }
    }

    public static bool AreTrackedPopupsSettledFast()
    {
        if (OpenPopups.Count == 0)
        {
            return false;
        }
        try
        {
            bool isFullscreen = ThemeHelper.IsFullscreenPresentationActive;
            var roots = new HashSet<XamlRoot>();
            if (App.MainWindowContent?.XamlRoot is { } xr1) roots.Add(xr1);
            if (App.MainWindowInstance?.Content?.XamlRoot is { } xr2) roots.Add(xr2);
            if (App.MainWindowInstance?.TransportBarElement?.XamlRoot is { } xr3) roots.Add(xr3);
            FlyoutHelper.CollectActiveXamlRoots(roots);

            int openCount = 0;
            foreach (var xr in roots)
            {
                var openPopups = FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xr);
                if (openPopups == null) continue;
                for (int i = 0; i < openPopups.Count; i++)
                {
                    Popup p = openPopups[i];
                    if (p == null || !p.IsOpen) continue;
                    openCount++;
                    if (!OpenPopups.Contains(p))
                    {
                        return false;
                    }
                    if (p.Child is MenuFlyoutPresenter mfp)
                    {
                        if ((isFullscreen && !StyledFullscreenPresenters.Contains(mfp)) || !SettledSubMenuPresenters.Contains(mfp))
                        {
                            return false;
                        }
                        if (isFullscreen && !TransportBar.IsRootMenuPresenter(mfp))
                        {
                            try
                            {
                                Point pt = mfp.TransformToVisual(null).TransformPoint(new Point(0, 0));
                                if (pt.X <= 2.0 && pt.Y <= 2.0)
                                {
                                    return false;
                                }
                            }
                            catch { return false; }
                        }
                    }
                    else if (p.Child is FlyoutPresenter fp)
                    {
                        if (isFullscreen && !StyledFullscreenPresenters.Contains(fp))
                        {
                            return false;
                        }
                    }
                    else if (p.Child != null)
                    {
                        var childMfp = FindChild<MenuFlyoutPresenter>(p.Child);
                        if (childMfp != null && ((isFullscreen && !StyledFullscreenPresenters.Contains(childMfp)) || !SettledSubMenuPresenters.Contains(childMfp)))
                        {
                            return false;
                        }
                    }
                }
            }
            return openCount == OpenPopups.Count;
        }
        catch
        {
            return false;
        }
    }

    public static void RevealUnsettledMenuPresenters()
    {
        try
        {
            var roots = new HashSet<XamlRoot>();
            if (App.MainWindowContent?.XamlRoot is { } xr1) roots.Add(xr1);
            if (App.MainWindowInstance?.Content?.XamlRoot is { } xr2) roots.Add(xr2);
            if (App.MainWindowInstance?.TransportBarElement?.XamlRoot is { } xr3) roots.Add(xr3);
            FlyoutHelper.CollectActiveXamlRoots(roots);
            foreach (var xr in roots)
            {
                foreach (var p in FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xr))
                {
                    if (p == null || !p.IsOpen || p.Child == null) continue;
                    if (p.Child is MenuFlyoutPresenter mfp)
                    {
                        if (mfp.Opacity != 1.0) mfp.Opacity = 1.0;
                        mfp.IsHitTestVisible = true;
                    }
                    else
                    {
                        foreach (var childMfp in FindChildren<MenuFlyoutPresenter>(p.Child))
                        {
                            if (childMfp.Opacity != 1.0) childMfp.Opacity = 1.0;
                            childMfp.IsHitTestVisible = true;
                        }
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static bool AreAllActivePresentersSettled()
    {
        try
        {
            bool isFullscreen = ThemeHelper.IsFullscreenPresentationActive;
            var roots = new HashSet<XamlRoot>();
            if (App.MainWindowContent?.XamlRoot is { } xr1) roots.Add(xr1);
            if (App.MainWindowInstance?.Content?.XamlRoot is { } xr2) roots.Add(xr2);
            if (App.MainWindowInstance?.TransportBarElement?.XamlRoot is { } xr3) roots.Add(xr3);
            FlyoutHelper.CollectActiveXamlRoots(roots);
            foreach (var xr in roots)
            {
                var openPopups = FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xr);
                if (openPopups == null) continue;
                foreach (var p in openPopups)
                {
                    if (p == null || !p.IsOpen) continue;
                    if (p.Child is MenuFlyoutPresenter mfp)
                    {
                        if (isFullscreen && !StyledFullscreenPresenters.Contains(mfp)) return false;
                        if (!TransportBar.IsRootMenuPresenter(mfp) && !SettledSubMenuPresenters.Contains(mfp)) return false;
                        if (isFullscreen && !TransportBar.IsRootMenuPresenter(mfp))
                        {
                            try
                            {
                                Point pt = mfp.TransformToVisual(null).TransformPoint(new Point(0, 0));
                                if (pt.X <= 2.0 && pt.Y <= 2.0) return false;
                            }
                            catch { return false; }
                        }
                    }
                    else if (p.Child is FlyoutPresenter fp)
                    {
                        if (isFullscreen && !StyledFullscreenPresenters.Contains(fp)) return false;
                    }
                    else if (p.Child != null)
                    {
                        var childMfp = FindChild<MenuFlyoutPresenter>(p.Child);
                        if (childMfp != null)
                        {
                            if (isFullscreen && !StyledFullscreenPresenters.Contains(childMfp)) return false;
                            if (!TransportBar.IsRootMenuPresenter(childMfp) && !SettledSubMenuPresenters.Contains(childMfp)) return false;
                        }
                    }
                }
            }
            return true;
        }
        catch
        {
            return true;
        }
    }

    public static double CalculateSubMenuPlacementX(
        Rect parentRect,
        double childWidth,
        double untransformedLeft,
        double untransformedTop,
        double childHeight,
        IReadOnlyList<Rect> existingMenuRects,
        double rootWidth,
        double margin = 8.0,
        double gap = 8.0,
        bool parentCascadedLeft = false)
    {
        double left = parentRect.Left;
        double rightCand = parentRect.Right + gap;
        double rightEnd = rightCand + childWidth;
        bool rightFits = rightEnd <= rootWidth - margin && !CollidesWithAnyMenu(rightCand, rightEnd);

        double leftEdge = left - gap;
        double leftCand = leftEdge - childWidth;
        bool leftFits = leftCand >= margin && !CollidesWithAnyMenu(leftCand, leftEdge);

        if (rightFits && !leftFits) return rightCand;
        if (leftFits && !rightFits) return leftCand;
        if (rightFits && leftFits) return parentCascadedLeft ? leftCand : rightCand;

        double clampedLeft = Math.Clamp(leftCand, margin, Math.Max(margin, rootWidth - margin - childWidth));
        double clampedRight = Math.Clamp(rightCand, margin, Math.Max(margin, rootWidth - margin - childWidth));
        double overlapLeft = CalculateTotalOverlap(clampedLeft, clampedLeft + childWidth, existingMenuRects, untransformedTop, childHeight);
        double overlapRight = CalculateTotalOverlap(clampedRight, clampedRight + childWidth, existingMenuRects, untransformedTop, childHeight);
        return overlapLeft <= overlapRight ? clampedLeft : clampedRight;

        bool CollidesWithAnyMenu(double candL, double candR)
        {
            for (int i = 0; i < existingMenuRects.Count; i++)
            {
                Rect r = existingMenuRects[i];
                if (VerticallyOverlaps(r) && candR > r.Left - gap + 1e-6 && candL < r.Right + gap - 1e-6)
                {
                    return true;
                }
            }
            return false;
        }

        bool VerticallyOverlaps(Rect r)
        {
            if (r.Width <= 0.0 || r.Height <= 0.0) return false;
            if (untransformedTop <= 0.0 || childHeight <= 0.0) return true;
            return untransformedTop + childHeight > r.Top && untransformedTop < r.Bottom;
        }
    }

    private static double CalculateTotalOverlap(double candLeft, double candRight, IReadOnlyList<Rect> rects, double top, double height)
    {
        double overlap = 0.0;
        for (int i = 0; i < rects.Count; i++)
        {
            Rect rect = rects[i];
            if (rect.Width > 0.0 && rect.Height > 0.0 && top + height > rect.Top && top < rect.Bottom)
            {
                double x0 = Math.Max(candLeft, rect.Left);
                double x1 = Math.Min(candRight, rect.Right);
                if (x1 > x0)
                {
                    overlap += x1 - x0;
                }
            }
        }
        return overlap;
    }

    public static double CalculateSubMenuPlacementY(double preferredTop, double childHeight, double rootHeight, double margin = 8.0)
    {
        if (rootHeight <= 0.0)
        {
            return Math.Max(margin, preferredTop);
        }
        double max = Math.Max(margin, rootHeight - margin - childHeight);
        return Math.Clamp(preferredTop, margin, max);
    }

    public static void InvalidateChildSubMenuGeometryCache()
    {
        SettledSubMenuPresenters.Clear();
        SettledMenuRects.Clear();
        PopupShiftCounts.Clear();
        _clearPendingShifts?.Invoke();
    }

    public static void InvalidateSubMenuGeometryCache()
    {
        SettledSubMenuPresenters.Clear();
        SettledMenuRects.Clear();
        CachedParentMap.Clear();
        StyledFullscreenPresenters.Clear();
        PopupShiftCounts.Clear();
        OpenPopups.Clear();
        ClearTrackedPopupRoots();
        _clearPendingShifts?.Invoke();
    }

    public static bool IsPresenterStyled(Control? presenter) =>
        presenter != null && StyledFullscreenPresenters.Contains(presenter);

    public static bool HasOpenFullscreenPopups =>
        ThemeHelper.IsFullscreenPresentationActive &&
        (OpenPopups.Count > 0 || (App.MainWindowInstance?.IsFullscreenOverlayFlyoutOpen == true));

    public static bool IsSubMenuGeometrySettled(MenuFlyoutPresenter? presenter) =>
        presenter != null && SettledSubMenuPresenters.Contains(presenter);

    private static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            T? nested = FindChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static List<T> FindChildren<T>(DependencyObject? parent) where T : DependencyObject
    {
        var list = new List<T>();
        if (parent == null) return list;
        Collect(parent, list);
        return list;

        static void Collect(DependencyObject p, List<T> acc)
        {
            int count = VisualTreeHelper.GetChildrenCount(p);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(p, i);
                if (child is T item) acc.Add(item);
                Collect(child, acc);
            }
        }
    }
}
