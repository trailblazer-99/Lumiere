using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Runtime diagnostic and self-healing sentinel that prevents visual occlusion,
/// Z-order inversions, and DirectComposition animation drift on video swapchain surfaces.
/// </summary>
public static class VisualDiagnosticsHelper
{
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private static readonly ConditionalWeakTable<UIElement, object> s_translationEnabledElements = new();

    /// <summary>
    /// Enables or disables DirectComposition <c>Translation</c> on <paramref name="element"/>
    /// while tracking ownership so stopping <c>"Translation"</c> never raises a first-chance 0x80070057 exception.
    /// </summary>
    public static void SetTranslationEnabled(UIElement? element, Visual? visual, bool enabled)
    {
        if (element == null)
        {
            return;
        }

        if (enabled)
        {
            try
            {
                ElementCompositionPreview.SetIsTranslationEnabled(element, true);
                s_translationEnabledElements.AddOrUpdate(element, new object());
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return;
        }

        SafeStopVisualAnimations(visual, element, "Translation");
        try
        {
            element.Translation = Vector3.Zero;
            s_translationEnabledElements.Remove(element);
            ElementCompositionPreview.SetIsTranslationEnabled(element, false);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    /// <summary>
    /// Marks <paramref name="element"/> as having DirectComposition <c>Translation</c> enabled.
    /// </summary>
    public static void EnableTranslation(UIElement? element)
    {
        SetTranslationEnabled(element, visual: null, enabled: true);
    }

    /// <summary>
    /// Records that <paramref name="element"/> already has DirectComposition <c>Translation</c> enabled
    /// via <see cref="ElementCompositionPreview.SetIsTranslationEnabled"/>.
    /// </summary>
    public static void MarkTranslationEnabled(UIElement? element)
    {
        if (element != null)
        {
            s_translationEnabledElements.AddOrUpdate(element, new object());
        }
    }

    /// <summary>
    /// Stops one or more Composition animations on <paramref name="visual"/> safely, skipping
    /// <c>"Translation"</c> whenever it has not been attached to <paramref name="translationOwner"/>.
    /// </summary>
    public static void SafeStopVisualAnimations(Visual? visual, UIElement? translationOwner, params string[] propertyNames)
    {
        if (visual == null || propertyNames == null || propertyNames.Length == 0)
        {
            return;
        }

        foreach (string propertyName in propertyNames)
        {
            if (string.IsNullOrEmpty(propertyName))
            {
                continue;
            }

            if (string.Equals(propertyName, "Translation", StringComparison.Ordinal))
            {
                if (translationOwner == null || !s_translationEnabledElements.TryGetValue(translationOwner, out _))
                {
                    continue;
                }
            }

            try
            {
                visual.StopAnimation(propertyName);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    /// <summary>
    /// Audits the VideoPage host hierarchy and auto-heals any opaque background brushes
    /// that would otherwise block the underlying hardware swapchain surface in windowed mode.
    /// </summary>
    public static void ValidateVideoHostIntegrity(
        FrameworkElement? page,
        FrameworkElement? host,
        FrameworkElement? floatingContainer,
        NavigationView? navigationView)
    {
        if (page == null || host == null) return;

        try
        {
            // 1. Audit VideoPlayerContainer background brush
            var container = page.FindName("VideoPlayerContainer") as FrameworkElement;
            EnsureElementBackgroundIsTransparent(container, "VideoPlayerContainer");

            // 2. Audit VideoPlayerHost background brush
            EnsureElementBackgroundIsTransparent(host, "VideoPlayerHost");

            // 3. Verify Z-Order invariants
            if (floatingContainer != null && navigationView != null)
            {
                int floatingZ = Canvas.GetZIndex(floatingContainer);
                int navZ = Canvas.GetZIndex(navigationView);

                // Ensure navigation chrome maintains at least Z-index 25 in windowed mode
                if (navZ < 25)
                {
                    Canvas.SetZIndex(navigationView, 25);
                    navZ = 25;
                }

                // In windowed mode, floating swapchain should sit below navigation chrome (Z:10 < Z:25)
                // so dropdowns and sidebars render cleanly on top, while the transparent host reveals the video.
                if (floatingZ >= navZ && floatingZ < 100)
                {
                    if (floatingZ != 10)
                    {
                        Debug.WriteLine($"[VisualDiagnostics] Inverted windowed Z-Index detected: FloatingVideoContainer={floatingZ}, RootNavigationView={navZ}. Normalizing FloatingVideoContainer to 10.");
                        Canvas.SetZIndex(floatingContainer, 10);
                    }
                }
            }

            // 4. Audit zero-dimension warning
            if (host.IsLoaded && (host.ActualWidth <= 0 || host.ActualHeight <= 0))
            {
                Debug.WriteLine("[VisualDiagnostics] WARNING: VideoPlayerHost has 0x0 actual dimensions after layout load.");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VisualDiagnostics] Error auditing video host integrity: {ex.Message}");
        }
    }

    /// <summary>
    /// Checks and automatically neutralizes any non-transparent background brush.
    /// </summary>
    public static void EnsureElementBackgroundIsTransparent(FrameworkElement? element, string elementName)
    {
        if (element == null) return;

        Brush? brush = null;
        if (element is Panel panel)
        {
            brush = panel.Background;
        }
        else if (element is Border border)
        {
            brush = border.Background;
        }
        else if (element is ContentControl cc)
        {
            brush = cc.Background;
        }

        if (brush is SolidColorBrush scb && scb.Color.A > 0)
        {
            Debug.WriteLine($"[VisualDiagnostics] OCCLUSION DETECTED: {elementName} has opaque background " +
                            $"(#{scb.Color.A:X2}{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}) which blocks the hardware swapchain! " +
                            $"Auto-healing to Transparent.");

            if (element is Panel p) p.Background = TransparentBrush;
            else if (element is Border b) b.Background = TransparentBrush;
            else if (element is ContentControl c) c.Background = TransparentBrush;
        }
    }

    /// <summary>
    /// Validates that DirectComposition visuals on the floating swapchain container have valid
    /// finite values and no residual animations or scale drift. Pass <paramref name="resetOffset"/> = false
    /// when the element is positioned via XAML <c>Margin</c>, since WinUI 3 stores Margin alignment in
    /// <c>Visual.Offset</c> and zeroing it unconditionally teleports the element to (0, 0).
    /// </summary>
    public static void ResetAndValidateVisualTransform(Microsoft.UI.Composition.Visual? visual, bool resetOffset = true)
    {
        if (visual == null) return;

        try
        {
            visual.StopAnimation("Offset");
            visual.StopAnimation("Scale");

            bool offsetInvalid = float.IsNaN(visual.Offset.X) || float.IsInfinity(visual.Offset.X) ||
                                 float.IsNaN(visual.Offset.Y) || float.IsInfinity(visual.Offset.Y);
            if (offsetInvalid)
            {
                Debug.WriteLine("[VisualDiagnostics] Anomaly: Visual Offset was NaN/Infinity. Resetting to Vector3.Zero.");
            }

            if (resetOffset || offsetInvalid)
            {
                visual.Offset = Vector3.Zero;
            }
            visual.Scale = Vector3.One;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VisualDiagnostics] Error resetting visual transforms: {ex.Message}");
        }
    }

    /// <summary>
    /// Validates the calculated docking position of the floating video container.
    /// Emits a diagnostic warning if coordinates appear uninitialized or shifted to the window origin,
    /// and substitutes the deterministic fallback coordinates.
    /// </summary>
    public static (double X, double Y) ValidateAndClampDockCoordinates(
        double x,
        double y,
        double fallbackX,
        double fallbackY)
    {
        // Anomaly: coordinates at or near window origin (0, 0), negative, NaN, infinity, or below minimal visual chrome boundaries (X < 12.0 or Y < 30.0)
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y) ||
            (Math.Abs(x) < 1.0 && Math.Abs(y) < 1.0) || x < 12.0 || y < 30.0)
        {
            Debug.WriteLine($"[VisualDiagnostics] Coordinate anomaly detected: Host at ({x:F1}, {y:F1}). " +
                            $"Window origin shift prevented! Applying fallback: ({fallbackX:F1}, {fallbackY:F1}).");
            return (fallbackX, fallbackY);
        }

        return (x, y);
    }

    /// <summary>
    /// Applies or updates a DirectComposition rounded-rectangle geometric clip on <paramref name="element"/>
    /// so swapchain-backed video surfaces stay cleanly clipped inside rounded container borders.
    /// </summary>
    public static void ApplyRoundedCornerClip(
        UIElement? element,
        float cornerRadius,
        ref CompositionGeometricClip? clipCache,
        float? explicitWidth = null,
        float? explicitHeight = null)
    {
        if (element == null)
        {
            return;
        }

        float w = explicitWidth ?? (element is FrameworkElement feW ? (float)feW.ActualWidth : 0f);
        float h = explicitHeight ?? (element is FrameworkElement feH ? (float)feH.ActualHeight : 0f);
        if (!float.IsFinite(w) || !float.IsFinite(h) || w <= 1f || h <= 1f || !float.IsFinite(cornerRadius) || cornerRadius <= 0.1f)
        {
            ClearVisualClip(element, ref clipCache);
            return;
        }

        try
        {
            Visual? visual = ElementCompositionPreview.GetElementVisual(element);
            Compositor? compositor = visual?.Compositor;
            if (visual == null || compositor == null)
            {
                return;
            }

            float clampedRadius = MathF.Min(cornerRadius, MathF.Min(w, h) * 0.5f);
            Vector2 targetSize = new(w, h);
            Vector2 targetRadius = new(clampedRadius, clampedRadius);

            if (clipCache?.Geometry is CompositionRoundedRectangleGeometry existingGeom)
            {
                existingGeom.Offset = Vector2.Zero;
                existingGeom.Size = targetSize;
                existingGeom.CornerRadius = targetRadius;
                if (!ReferenceEquals(visual.Clip, clipCache))
                {
                    visual.Clip = clipCache;
                }
                return;
            }

            ClearVisualClip(element, ref clipCache);
            var geom = compositor.CreateRoundedRectangleGeometry();
            geom.Offset = Vector2.Zero;
            geom.Size = targetSize;
            geom.CornerRadius = targetRadius;

            var clip = compositor.CreateGeometricClip(geom);
            visual.Clip = clip;
            clipCache = clip;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VisualDiagnostics] ApplyRoundedCornerClip failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Removes any active DirectComposition clip from <paramref name="element"/> and disposes cached clip resources.
    /// </summary>
    public static void ClearVisualClip(UIElement? element, ref CompositionGeometricClip? clipCache)
    {
        try
        {
            if (element != null)
            {
                Visual? visual = ElementCompositionPreview.GetElementVisual(element);
                if (visual != null && visual.Clip != null)
                {
                    visual.Clip = null;
                }
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

        var old = clipCache;
        clipCache = null;
        if (old != null)
        {
            try
            {
                var geom = old.Geometry;
                old.Dispose();
                geom?.Dispose();
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
    }
}
