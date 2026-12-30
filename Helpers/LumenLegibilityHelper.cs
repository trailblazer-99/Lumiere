using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace LumiereMediaPlayer.Helpers;

public enum LumenEdgeStyle
{
    TightDualHalo,
    HardFourWayOutline
}

/// <summary>
/// Pure Lumen text and icon legibility utilities (zero pane veil, zero box fill, zero sheen):
/// 1) Per-element screen-rect-mapped Rec.709 mean + P85 luminance sampling (letterbox-aware)
///    with independent per-element hysteresis state.
/// 2) 2-layer tight micro-halo (default for Lumen) or crisp 4-cardinal black casing via
///    Composition GetAlphaMask(), with zero-offset aligned hosts preventing popup drift.
/// 3) Subtle optical weight bump for small captions over live refraction while preserving accent pills.
/// </summary>
public static class LumenLegibilityHelper
{
    public const double DefaultBrightThreshold = 0.48;
    public const double DefaultDarkThreshold = 0.40;
    private const double InkTransitionDurationMs = 95.0;

    /// <summary>
    /// Controls whether Lumen white typography uses a crisp 4-cardinal black casing
    /// (cinema-subtitle style) or the softer 2-layer tight halo.
    /// </summary>
    public static LumenEdgeStyle ActiveEdgeStyle { get; set; } = LumenEdgeStyle.TightDualHalo;

    private const string HaloGlyphTag = "__LumiereGlassHaloGlyph__";
    private const string HaloWrapperTag = "__LumiereGlassHaloWrapper__";

    private static readonly Color DarkInkColor = Color.FromArgb(255, 17, 17, 20);
    private static readonly Color LightInkColor = Colors.White;
    private static readonly Color LightSubInkColor = Color.FromArgb(238, 255, 255, 255);
    private static readonly Color DarkSubInkColor = Color.FromArgb(232, 17, 17, 20);

    private static SolidColorBrush? s_lightInkBrush;
    private static SolidColorBrush? s_darkInkBrush;
    private static SolidColorBrush? s_lightSubInkBrush;
    private static SolidColorBrush? s_darkSubInkBrush;

    private static readonly ConditionalWeakTable<FrameworkElement, InkStateBox> s_inkStates = new();
    private static readonly ConditionalWeakTable<TextBlock, TextHaloEntry> s_textHalos = new();
    private static readonly ConditionalWeakTable<FontIcon, IconHaloEntry> s_iconHalos = new();
    private static readonly ConditionalWeakTable<FrameworkElement, IconHaloEntry> s_elementGlyphHalos = new();

    private static readonly List<(WeakReference<TextBlock> Target, TextHaloEntry Entry)> s_activeTextTransitions = new();
    private static readonly List<(WeakReference<IconHaloEntry> Target, WeakReference<TextBlock> Glyph)> s_activeIconTransitions = new();
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? s_inkTransitionTimer;

    public readonly record struct LuminanceStats(
        double MeanLuma,
        double P85Luma,
        double EffectiveLuma,
        bool HasVideoOverlap);

    private sealed class InkStateBox
    {
        public bool IsDarkInk;
    }

    private sealed class TextHaloEntry
    {
        public Border? ShadowHost;
        public Grid? ParentGrid;
        public Grid? WrapperGrid;
        public ContentPresenter? HostContentPresenter;
        public ContainerVisual? HaloVisualContainer;
        public Point LastVisualOffset;
        public bool UsesCrossContainerOffset;
        public DropShadow? OutlineShadow;
        public DropShadow? AnchorShadow;
        public DropShadow[]? EdgeShadows;
        public SolidColorBrush? OwnedInkBrush;
        public bool LastDarkInk;
        public bool IsCompact;
        public bool IsSecondaryText;
        public double LastFontSize;
        public string? LastMaskText;
        public bool HasValidMask;
        public bool PendingLayoutRebuild;
        public bool IsTransitioning;
        public float CurrentInkBlend;
        public float StartInkBlend;
        public long TransitionStartTicks;
        public long VisibilityCallbackToken;
        public FontWeight? OriginalWeight;
        public int? OriginalCharSpacing;
        public Brush? OriginalForeground;
        public bool OverrodeForeground;
    }

    private sealed class IconHaloEntry
    {
        public Grid? HaloContainer;
        public Border? ShadowHost;
        public TextBlock? GlyphText;
        public Grid? ParentGrid;
        public Grid? WrapperGrid;
        public DropShadow? OutlineShadow;
        public DropShadow? AnchorShadow;
        public DropShadow[]? EdgeShadows;
        public long VisibilityCallbackToken;
        public bool LastDarkInk;
        public Color LastInkColor;
        public Color StartInkColor;
        public Color TargetInkColor;
        public string? LastGlyph;
        public bool HasValidMask;
        public bool PendingLayoutRebuild;
        public bool HiddenOriginal;
        public bool IsCompact;
        public bool IsDisabled;
        public bool IsTransitioning;
        public float CurrentInkBlend;
        public float StartInkBlend;
        public long TransitionStartTicks;
    }

    public static bool IsHaloElement(DependencyObject? element) =>
        element is FrameworkElement fe &&
        (ReferenceEquals(fe.Tag, HaloGlyphTag) || ReferenceEquals(fe.Tag, HaloWrapperTag));

    public static SolidColorBrush GetInkBrush(bool darkInkOnBright) =>
        darkInkOnBright
            ? (s_darkInkBrush ??= new SolidColorBrush(DarkInkColor))
            : (s_lightInkBrush ??= new SolidColorBrush(LightInkColor));

    public static SolidColorBrush GetSecondaryInkBrush(bool darkInkOnBright) =>
        darkInkOnBright
            ? (s_darkSubInkBrush ??= new SolidColorBrush(DarkSubInkColor))
            : (s_lightSubInkBrush ??= new SolidColorBrush(LightSubInkColor));

    public static bool GetCachedDarkInk(FrameworkElement? element) =>
        element != null && s_inkStates.TryGetValue(element, out var box) && box.IsDarkInk;

    public static void ResetCachedInk(FrameworkElement? element)
    {
        if (element != null && s_inkStates.TryGetValue(element, out var box))
        {
            box.IsDarkInk = false;
        }
    }

    /// <summary>
    /// Computes perceptual Rec.709 mean luminance [0..1] inside a normalized [0..1] region of a BGRA byte buffer.
    /// </summary>
    public static double SampleRegionMeanLuminance(
        byte[]? bgra,
        int width,
        int height,
        double normLeft,
        double normTop,
        double normRight,
        double normBottom)
    {
        if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
        {
            return 0.0;
        }

        int x0 = Math.Clamp((int)Math.Floor(Math.Min(normLeft, normRight) * width), 0, width - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(Math.Max(normLeft, normRight) * width), x0 + 1, width);
        int y0 = Math.Clamp((int)Math.Floor(Math.Min(normTop, normBottom) * height), 0, height - 1);
        int y1 = Math.Clamp((int)Math.Ceiling(Math.Max(normTop, normBottom) * height), y0 + 1, height);

        double sum = 0.0;
        int count = 0;
        for (int y = y0; y < y1; y++)
        {
            int rowBase = y * width * 4;
            for (int x = x0; x < x1; x++)
            {
                int idx = rowBase + x * 4;
                double b = bgra[idx] / 255.0;
                double g = bgra[idx + 1] / 255.0;
                double r = bgra[idx + 2] / 255.0;
                sum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                count++;
            }
        }

        return count > 0 ? Math.Clamp(sum / count, 0.0, 1.0) : 0.0;
    }

    /// <summary>
    /// Maps a control's screen rectangle in MainWindow root DIPs directly onto the video rectangle
    /// (treating uncovered letterbox bars as true black = 0.0) and reports mean + P85 luminance.
    /// </summary>
    public static LuminanceStats SampleRegionLuminanceStats(
        byte[]? bgra,
        int width,
        int height,
        Rect regionInRoot,
        Rect videoRectInRoot)
    {
        if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4 ||
            regionInRoot.Width <= 0.5 || regionInRoot.Height <= 0.5 ||
            videoRectInRoot.Width <= 0.5 || videoRectInRoot.Height <= 0.5)
        {
            return new LuminanceStats(0.0, 0.0, 0.0, false);
        }

        double interLeft = Math.Max(regionInRoot.Left, videoRectInRoot.Left);
        double interTop = Math.Max(regionInRoot.Top, videoRectInRoot.Top);
        double interRight = Math.Min(regionInRoot.Right, videoRectInRoot.Right);
        double interBottom = Math.Min(regionInRoot.Bottom, videoRectInRoot.Bottom);
        if (interRight <= interLeft + 0.5 || interBottom <= interTop + 0.5)
        {
            return new LuminanceStats(0.0, 0.0, 0.0, false);
        }

        double normLeft = (interLeft - videoRectInRoot.Left) / videoRectInRoot.Width;
        double normTop = (interTop - videoRectInRoot.Top) / videoRectInRoot.Height;
        double normRight = (interRight - videoRectInRoot.Left) / videoRectInRoot.Width;
        double normBottom = (interBottom - videoRectInRoot.Top) / videoRectInRoot.Height;

        int x0 = Math.Clamp((int)Math.Floor(normLeft * width), 0, width - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(normRight * width), x0 + 1, width);
        int y0 = Math.Clamp((int)Math.Floor(normTop * height), 0, height - 1);
        int y1 = Math.Clamp((int)Math.Ceiling(normBottom * height), y0 + 1, height);

        double regionArea = regionInRoot.Width * regionInRoot.Height;
        double interArea = (interRight - interLeft) * (interBottom - interTop);
        double coverage = Math.Clamp(interArea / Math.Max(1.0, regionArea), 0.0, 1.0);

        int capacity = Math.Max(1, (x1 - x0) * (y1 - y0));
        Span<double> samples = capacity <= 576 ? stackalloc double[capacity] : new double[capacity];
        int count = 0;
        double sum = 0.0;
        for (int y = y0; y < y1; y++)
        {
            int rowBase = y * width * 4;
            for (int x = x0; x < x1; x++)
            {
                int idx = rowBase + x * 4;
                double b = bgra[idx] / 255.0;
                double g = bgra[idx + 1] / 255.0;
                double r = bgra[idx + 2] / 255.0;
                double luma = Math.Clamp(0.2126 * r + 0.7152 * g + 0.0722 * b, 0.0, 1.0);
                samples[count++] = luma;
                sum += luma;
            }
        }

        if (count == 0)
        {
            return new LuminanceStats(0.0, 0.0, 0.0, false);
        }

        double meanLuma = (sum / count) * coverage;
        var used = samples[..count];
        used.Sort();
        int p85Idx = Math.Clamp((int)Math.Floor((count - 1) * 0.85), 0, count - 1);
        double p85Luma = used[p85Idx] * coverage;
        double effective = Math.Clamp(0.60 * meanLuma + 0.40 * p85Luma, 0.0, 1.0);
        return new LuminanceStats(meanLuma, p85Luma, effective, true);
    }

    public static bool TryGetElementRectInRoot(FrameworkElement? element, out Rect rectInRoot)
    {
        rectInRoot = default;
        if (element == null || !element.IsLoaded || element.ActualWidth <= 0.5 || element.ActualHeight <= 0.5)
        {
            return false;
        }

        try
        {
            var mainHost = Services.Display.LumenUiBackdropService.Instance.ResolveHost();
            if (mainHost != null && element.XamlRoot != null && mainHost.XamlRoot != null &&
                !ReferenceEquals(element.XamlRoot, mainHost.XamlRoot))
            {
                var origin = Controls.LumenRefractionLens.ResolveOriginInMainRoot(element, mainHost);
                rectInRoot = new Rect(origin.X, origin.Y, element.ActualWidth, element.ActualHeight);
                return true;
            }

            rectInRoot = element.TransformToVisual(null)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return rectInRoot.Width > 0.5 && rectInRoot.Height > 0.5;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return false;
        }
    }

    public static bool ResolveInkForElement(
        FrameworkElement? element,
        byte[]? bgra,
        Rect videoRectInRoot,
        bool currentlyDarkInk)
    {
        if (bgra == null || !TryGetElementRectInRoot(element, out var rect))
        {
            return currentlyDarkInk;
        }

        var stats = SampleRegionLuminanceStats(bgra, 32, 18, rect, videoRectInRoot);
        return ResolveAdaptiveInkMode(currentlyDarkInk, stats.EffectiveLuma);
    }

    /// <summary>
    /// Samples an individual element against its own screen rectangle with independent per-element hysteresis state.
    /// </summary>
    public static bool ResolveInkForElementWithState(
        FrameworkElement? element,
        byte[]? bgra,
        Rect videoRectInRoot)
    {
        if (element == null) return false;
        var box = s_inkStates.GetOrCreateValue(element);
        if (bgra != null && TryGetElementRectInRoot(element, out var rect))
        {
            var stats = SampleRegionLuminanceStats(bgra, 32, 18, rect, videoRectInRoot);
            box.IsDarkInk = ResolveAdaptiveInkMode(box.IsDarkInk, stats.EffectiveLuma);
        }
        return box.IsDarkInk;
    }

    /// <summary>
    /// Hysteresis-smoothed decision between dark ink on bright backgrounds (true)
    /// and crisp white ink on dark/mid backgrounds (false). Deadband prevents cut flicker.
    /// </summary>
    public static bool ResolveAdaptiveInkMode(
        bool currentlyDarkInk,
        double effectiveLuma,
        double brightThreshold = DefaultBrightThreshold,
        double darkThreshold = DefaultDarkThreshold)
    {
        if (double.IsNaN(effectiveLuma) || double.IsInfinity(effectiveLuma))
        {
            return currentlyDarkInk;
        }

        return currentlyDarkInk
            ? effectiveLuma >= darkThreshold
            : effectiveLuma > brightThreshold;
    }

    /// <summary>
    /// Attaches a crisp micro-outline + silhouette halo behind a TextBlock using an explicit sibling Border host.
    /// Fully dirty-checked and rebuilds on the next layout pass whenever text or size changes.
    /// </summary>
    public static void ApplyTextMicroHalo(
        Border? shadowHost,
        TextBlock? textBlock,
        bool enable,
        bool darkInkOnBright,
        bool applyOpticalWeightBump = false,
        bool isCompactLayer = false,
        bool overrideForeground = false,
        bool isSecondaryText = false)
    {
        if (textBlock == null) return;
        try
        {
            if (applyOpticalWeightBump)
            {
                ApplyOpticalWeightBump(textBlock, enable);
            }

            if (shadowHost == null) return;
            var entry = s_textHalos.GetOrCreateValue(textBlock);
            if (!enable || Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                entry.IsTransitioning = false;
                entry.OutlineShadow = null;
                entry.AnchorShadow = null;
                ElementCompositionPreview.SetElementChildVisual(shadowHost, null);
                entry.HasValidMask = false;
                entry.LastMaskText = null;
                RestoreTextForegroundIfOverridden(textBlock, entry);
                return;
            }

            entry.IsSecondaryText = isSecondaryText;
            if (overrideForeground)
            {
                EnsureOwnedTextBrush(textBlock, entry, darkInkOnBright);
            }

            bool hasSize = textBlock.ActualWidth > 0.5 && textBlock.ActualHeight > 0.5;
            string currentText = textBlock.Text ?? string.Empty;
            bool textChanged = !string.Equals(entry.LastMaskText, currentText, StringComparison.Ordinal);
            bool hostChanged = !ReferenceEquals(entry.ShadowHost, shadowHost);
            bool needsGeometryRebuild = hostChanged ||
                                        entry.IsCompact != isCompactLayer ||
                                        Math.Abs(entry.LastFontSize - textBlock.FontSize) > 0.1 ||
                                        textChanged ||
                                        (hasSize && !entry.HasValidMask);
            bool inkChanged = entry.LastDarkInk != darkInkOnBright;

            if (hostChanged)
            {
                shadowHost.HorizontalAlignment = HorizontalAlignment.Stretch;
                shadowHost.VerticalAlignment = VerticalAlignment.Stretch;
                shadowHost.Margin = new Thickness(0);
            }

            entry.ShadowHost = shadowHost;
            entry.IsCompact = isCompactLayer;
            entry.LastFontSize = textBlock.FontSize;
            entry.LastMaskText = currentText;

            if (!needsGeometryRebuild)
            {
                if (inkChanged || (overrideForeground && !entry.IsTransitioning))
                {
                    StartOrSnapTextTransition(textBlock, entry, darkInkOnBright, snap: !entry.HasValidMask);
                }
                return;
            }

            entry.LastDarkInk = darkInkOnBright;
            if (textChanged && hasSize && !hostChanged && entry.IsCompact == isCompactLayer &&
                entry.OutlineShadow is { } existingOutline &&
                entry.AnchorShadow is { } existingAnchor &&
                entry.HaloVisualContainer != null)
            {
                // Reuse existing ContainerVisual, DropShadows, and ExpressionAnimations — only swap alpha mask.
                var newMask = textBlock.GetAlphaMask();
                existingOutline.Mask = newMask;
                existingAnchor.Mask = newMask;
                if (entry.EdgeShadows != null)
                {
                    for (int s = 0; s < entry.EdgeShadows.Length; s++)
                    {
                        entry.EdgeShadows[s].Mask = newMask;
                    }
                }
                entry.HasValidMask = true;
                StartOrSnapTextTransition(textBlock, entry, darkInkOnBright, snap: !inkChanged);
                return;
            }
            if (!hasSize || textChanged)
            {
                entry.HasValidMask = false;
                SchedulePostLayoutTextRebuild(textBlock, entry);
                return;
            }

            var (outline, anchor, edgeShadows) = BuildCrispHaloVisual(
                shadowHost,
                textBlock,
                darkInkOnBright,
                isCompactLayer,
                usesCrossContainerOffset: false,
                out var visualContainer,
                out var relOffset);
            entry.OutlineShadow = outline;
            entry.AnchorShadow = anchor;
            entry.EdgeShadows = edgeShadows;
            entry.HaloVisualContainer = visualContainer;
            entry.LastVisualOffset = relOffset;
            entry.HasValidMask = true;
            StartOrSnapTextTransition(textBlock, entry, darkInkOnBright, snap: true);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void SchedulePostLayoutTextRebuild(TextBlock textBlock, TextHaloEntry entry)
    {
        if (entry.PendingLayoutRebuild) return;
        entry.PendingLayoutRebuild = true;

        void PerformRebuild()
        {
            entry.PendingLayoutRebuild = false;
            if (entry.ShadowHost != null && !Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                try
                {
                    var (outline, anchor, edgeShadows) = BuildCrispHaloVisual(
                        entry.ShadowHost,
                        textBlock,
                        entry.LastDarkInk,
                        entry.IsCompact,
                        entry.UsesCrossContainerOffset,
                        out var visualContainer,
                        out var relOffset);
                    entry.OutlineShadow = outline;
                    entry.AnchorShadow = anchor;
                    entry.EdgeShadows = edgeShadows;
                    entry.HaloVisualContainer = visualContainer;
                    entry.LastVisualOffset = relOffset;
                    entry.HasValidMask = true;
                    entry.LastMaskText = textBlock.Text ?? string.Empty;
                    ApplyTextHaloBlend(textBlock, entry, entry.LastDarkInk ? 1f : 0f);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }

        if (textBlock.ActualWidth > 0.5 && textBlock.ActualHeight > 0.5 && textBlock.DispatcherQueue != null)
        {
            textBlock.DispatcherQueue.TryEnqueue(PerformRebuild);
            return;
        }

        EventHandler<object>? onLayout = null;
        onLayout = (_, _) =>
        {
            if (textBlock.ActualWidth <= 0.5 || textBlock.ActualHeight <= 0.5) return;
            textBlock.LayoutUpdated -= onLayout;
            PerformRebuild();
        };
        textBlock.LayoutUpdated += onLayout;
    }

    /// <summary>
    /// Applies a subtle optical weight bump (Normal -> Medium, +12 character spacing) to small labels in Glass mode
    /// so thin glyph strokes never fracture over refracted edges; restores originals cleanly when disabled.
    /// </summary>
    public static void ApplyOpticalWeightBump(TextBlock textBlock, bool enable)
    {
        if (textBlock == null) return;
        var entry = s_textHalos.GetOrCreateValue(textBlock);
        if (enable)
        {
            entry.OriginalWeight ??= textBlock.FontWeight;
            entry.OriginalCharSpacing ??= textBlock.CharacterSpacing;
            if (textBlock.FontSize <= 13.5 && textBlock.FontSize >= 9.5 && entry.OriginalWeight.Value.Weight < FontWeights.Medium.Weight)
            {
                textBlock.FontWeight = FontWeights.Medium;
            }
            if (textBlock.FontSize <= 12.5 && textBlock.FontSize >= 9.5 && entry.OriginalCharSpacing.Value < 12)
            {
                textBlock.CharacterSpacing = 12;
            }
        }
        else
        {
            if (entry.OriginalWeight.HasValue)
            {
                textBlock.FontWeight = entry.OriginalWeight.Value;
                entry.OriginalWeight = null;
            }
            if (entry.OriginalCharSpacing.HasValue)
            {
                textBlock.CharacterSpacing = entry.OriginalCharSpacing.Value;
                entry.OriginalCharSpacing = null;
            }
        }
    }

    /// <summary>
    /// Attaches a crisp micro-outline + silhouette halo directly behind a TextBlock inside a Grid, StackPanel, or Border.
    /// </summary>
    public static void ApplyInlineTextMicroHalo(
        TextBlock? textBlock,
        bool enable,
        bool darkInkOnBright,
        bool applyOpticalWeightBump = false,
        bool isCompactLayer = false,
        bool overrideForeground = false,
        bool isSecondaryText = false)
    {
        if (textBlock == null || IsHaloElement(textBlock)) return;
        try
        {
            if (applyOpticalWeightBump)
            {
                ApplyOpticalWeightBump(textBlock, enable);
            }

            if (!enable || Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                if (s_textHalos.TryGetValue(textBlock, out var existing))
                {
                    existing.IsTransitioning = false;
                    existing.OutlineShadow = null;
                    existing.AnchorShadow = null;
                    existing.EdgeShadows = null;
                    existing.HaloVisualContainer = null;
                    if (existing.ShadowHost != null)
                    {
                        ElementCompositionPreview.SetElementChildVisual(existing.ShadowHost, null);
                        existing.ShadowHost.Visibility = Visibility.Collapsed;
                        if (existing.WrapperGrid == null)
                        {
                            existing.ParentGrid?.Children.Remove(existing.ShadowHost);
                            existing.ShadowHost = null;
                            existing.ParentGrid = null;
                            existing.HostContentPresenter = null;
                            existing.UsesCrossContainerOffset = false;
                            existing.LastVisualOffset = default;
                        }
                    }
                    existing.HasValidMask = false;
                    existing.LastMaskText = null;
                    RestoreTextForegroundIfOverridden(textBlock, existing);
                }
                return;
            }

            var entry = s_textHalos.GetOrCreateValue(textBlock);
            entry.IsSecondaryText = isSecondaryText;
            if (overrideForeground)
            {
                EnsureOwnedTextBrush(textBlock, entry, darkInkOnBright);
            }

            bool createdHost = EnsureTextShadowHost(textBlock, entry);
            if (entry.ShadowHost == null)
            {
                return;
            }

            var targetVisibility = entry.HostContentPresenter?.Visibility ?? textBlock.Visibility;
            if (entry.ShadowHost.Visibility != targetVisibility)
            {
                entry.ShadowHost.Visibility = targetVisibility;
            }

            bool hasSize = textBlock.ActualWidth > 0.5 && textBlock.ActualHeight > 0.5;
            string currentText = textBlock.Text ?? string.Empty;
            bool textChanged = !string.Equals(entry.LastMaskText, currentText, StringComparison.Ordinal);
            bool needsGeometryRebuild = createdHost ||
                                        entry.IsCompact != isCompactLayer ||
                                        Math.Abs(entry.LastFontSize - textBlock.FontSize) > 0.1 ||
                                        textChanged ||
                                        (hasSize && !entry.HasValidMask);
            bool inkChanged = entry.LastDarkInk != darkInkOnBright;

            entry.IsCompact = isCompactLayer;
            entry.LastFontSize = textBlock.FontSize;
            entry.LastMaskText = currentText;

            if (!needsGeometryRebuild)
            {
                if (entry.UsesCrossContainerOffset && entry.HaloVisualContainer != null &&
                    TryGetRelativeOffset(textBlock, entry.ShadowHost, out var curPt) &&
                    (Math.Abs(curPt.X - entry.LastVisualOffset.X) > 0.25 ||
                     Math.Abs(curPt.Y - entry.LastVisualOffset.Y) > 0.25))
                {
                    entry.HaloVisualContainer.Offset = new Vector3((float)curPt.X, (float)curPt.Y, 0f);
                    entry.LastVisualOffset = curPt;
                }
                if (inkChanged)
                {
                    StartOrSnapTextTransition(textBlock, entry, darkInkOnBright, snap: !entry.HasValidMask);
                }
                return;
            }

            entry.LastDarkInk = darkInkOnBright;
            if (textChanged && hasSize && entry.IsCompact == isCompactLayer &&
                entry.OutlineShadow is { } existingOutline &&
                entry.AnchorShadow is { } existingAnchor &&
                entry.HaloVisualContainer != null)
            {
                // Reuse existing ContainerVisual, DropShadows, and ExpressionAnimations — only swap alpha mask.
                var newMask = textBlock.GetAlphaMask();
                existingOutline.Mask = newMask;
                existingAnchor.Mask = newMask;
                if (entry.EdgeShadows != null)
                {
                    for (int s = 0; s < entry.EdgeShadows.Length; s++)
                    {
                        entry.EdgeShadows[s].Mask = newMask;
                    }
                }
                entry.HasValidMask = true;
                StartOrSnapTextTransition(textBlock, entry, darkInkOnBright, snap: !inkChanged);
                return;
            }
            if (!hasSize || textChanged)
            {
                entry.HasValidMask = false;
                SchedulePostLayoutTextRebuild(textBlock, entry);
                return;
            }

            var (outline, anchor, edgeShadows) = BuildCrispHaloVisual(
                entry.ShadowHost,
                textBlock,
                darkInkOnBright,
                isCompactLayer,
                entry.UsesCrossContainerOffset,
                out var visualContainer,
                out var relOffset);
            entry.OutlineShadow = outline;
            entry.AnchorShadow = anchor;
            entry.EdgeShadows = edgeShadows;
            entry.HaloVisualContainer = visualContainer;
            entry.LastVisualOffset = relOffset;
            entry.HasValidMask = true;
            StartOrSnapTextTransition(textBlock, entry, darkInkOnBright, snap: true);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static bool EnsureTextShadowHost(TextBlock textBlock, TextHaloEntry entry)
    {
        if (entry.ShadowHost != null && entry.ParentGrid != null)
        {
            if (ReferenceEquals(textBlock.Parent, entry.ParentGrid) ||
                (entry.UsesCrossContainerOffset && ReferenceEquals(VisualTreeHelper.GetParent(textBlock), entry.HostContentPresenter)))
            {
                return false;
            }
            if (entry.WrapperGrid == null)
            {
                ElementCompositionPreview.SetElementChildVisual(entry.ShadowHost, null);
                entry.ParentGrid.Children.Remove(entry.ShadowHost);
                entry.ShadowHost = null;
                entry.ParentGrid = null;
                entry.HostContentPresenter = null;
                entry.UsesCrossContainerOffset = false;
                entry.HaloVisualContainer = null;
                entry.LastVisualOffset = default;
            }
        }

        if (textBlock.Parent is Grid parentGrid)
        {
            // Keep empty host Border stretched to the full Grid cell (0,0 origin).
            // Copying Center/Right/Bottom alignment onto a 0x0 empty Border shifts its
            // origin to the cell center/edge, causing separated black double-vision text.
            var host = new Border
            {
                Tag = HaloGlyphTag,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0),
                UseLayoutRounding = true
            };
            Grid.SetRow(host, Grid.GetRow(textBlock));
            Grid.SetColumn(host, Grid.GetColumn(textBlock));
            Grid.SetRowSpan(host, Grid.GetRowSpan(textBlock));
            Grid.SetColumnSpan(host, Grid.GetColumnSpan(textBlock));

            int idx = parentGrid.Children.IndexOf(textBlock);
            if (idx >= 0) parentGrid.Children.Insert(idx, host);
            else parentGrid.Children.Add(host);

            entry.ShadowHost = host;
            entry.ParentGrid = parentGrid;
            entry.HostContentPresenter = null;
            entry.UsesCrossContainerOffset = false;
            return true;
        }

        if (textBlock.Parent is StackPanel sp && !sp.IsItemsHost)
        {
            var (wrapper, host) = WrapInHaloGrid(sp, textBlock, out long token);
            entry.WrapperGrid = wrapper;
            entry.ParentGrid = wrapper;
            entry.ShadowHost = host;
            entry.HostContentPresenter = null;
            entry.UsesCrossContainerOffset = false;
            entry.VisibilityCallbackToken = token;
            return true;
        }

        if (textBlock.Parent is Border border && ReferenceEquals(border.Child, textBlock))
        {
            var (wrapper, host) = WrapBorderChildInHaloGrid(border, textBlock, out long token);
            entry.WrapperGrid = wrapper;
            entry.ParentGrid = wrapper;
            entry.ShadowHost = host;
            entry.HostContentPresenter = null;
            entry.UsesCrossContainerOffset = false;
            entry.VisibilityCallbackToken = token;
            return true;
        }

        if (VisualTreeHelper.GetParent(textBlock) is ContentPresenter cp)
        {
            if (ReferenceEquals(cp.Content, textBlock))
            {
                var wrapper = new Grid
                {
                    Tag = HaloWrapperTag,
                    HorizontalAlignment = textBlock.HorizontalAlignment,
                    VerticalAlignment = textBlock.VerticalAlignment,
                    Margin = textBlock.Margin,
                    Visibility = textBlock.Visibility
                };
                var host = new Border
                {
                    Tag = HaloGlyphTag,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Margin = new Thickness(0),
                    UseLayoutRounding = true
                };
                cp.Content = null;
                textBlock.Margin = new Thickness(0);
                wrapper.Children.Add(host);
                wrapper.Children.Add(textBlock);
                cp.Content = wrapper;

                entry.WrapperGrid = wrapper;
                entry.ParentGrid = wrapper;
                entry.ShadowHost = host;
                entry.HostContentPresenter = cp;
                entry.UsesCrossContainerOffset = false;
                entry.VisibilityCallbackToken = textBlock.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
                {
                    wrapper.Visibility = textBlock.Visibility;
                });
                return true;
            }

            var cpParent = VisualTreeHelper.GetParent(cp);
            if (cpParent is Grid cpGrid)
            {
                var host = new Border
                {
                    Tag = HaloGlyphTag,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Margin = new Thickness(0),
                    UseLayoutRounding = true
                };
                Grid.SetRow(host, Grid.GetRow(cp));
                Grid.SetColumn(host, Grid.GetColumn(cp));
                Grid.SetRowSpan(host, Grid.GetRowSpan(cp));
                Grid.SetColumnSpan(host, Grid.GetColumnSpan(cp));

                int cpIdx = cpGrid.Children.IndexOf(cp);
                if (cpIdx >= 0) cpGrid.Children.Insert(cpIdx, host);
                else cpGrid.Children.Add(host);

                entry.ShadowHost = host;
                entry.ParentGrid = cpGrid;
                entry.HostContentPresenter = cp;
                entry.UsesCrossContainerOffset = true;
                return true;
            }

            if (cpParent is Border cpBorder && ReferenceEquals(cpBorder.Child, cp))
            {
                var (wrapper, host) = WrapBorderChildInHaloGrid(cpBorder, cp, out long token);
                entry.WrapperGrid = wrapper;
                entry.ParentGrid = wrapper;
                entry.ShadowHost = host;
                entry.HostContentPresenter = cp;
                entry.UsesCrossContainerOffset = true;
                entry.VisibilityCallbackToken = token;
                return true;
            }

            if (cpParent is StackPanel cpSp && !cpSp.IsItemsHost)
            {
                var (wrapper, host) = WrapInHaloGrid(cpSp, cp, out long token);
                entry.WrapperGrid = wrapper;
                entry.ParentGrid = wrapper;
                entry.ShadowHost = host;
                entry.HostContentPresenter = cp;
                entry.UsesCrossContainerOffset = true;
                entry.VisibilityCallbackToken = token;
                return true;
            }
        }

        return false;
    }

    private static (Grid Wrapper, Border ShadowHost) WrapBorderChildInHaloGrid(Border border, FrameworkElement element, out long visibilityToken)
    {
        var wrapper = new Grid
        {
            Tag = HaloWrapperTag,
            HorizontalAlignment = element.HorizontalAlignment,
            VerticalAlignment = element.VerticalAlignment,
            Margin = element.Margin,
            Visibility = element.Visibility
        };
        var host = new Border
        {
            Tag = HaloGlyphTag,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0),
            UseLayoutRounding = true
        };
        border.Child = null;
        element.Margin = new Thickness(0);
        wrapper.Children.Add(host);
        wrapper.Children.Add(element);
        border.Child = wrapper;

        visibilityToken = element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            wrapper.Visibility = element.Visibility;
        });
        return (wrapper, host);
    }

    private static bool TryGetRelativeOffset(FrameworkElement target, FrameworkElement host, out Point pt)
    {
        try
        {
            pt = target.TransformToVisual(host).TransformPoint(new Point(0, 0));
            return true;
        }
        catch
        {
            pt = default;
            return false;
        }
    }

    private static (Grid Wrapper, Border ShadowHost) WrapInHaloGrid(StackPanel sp, FrameworkElement element, out long visibilityToken)
    {
        int idx = sp.Children.IndexOf(element);
        var wrapper = new Grid
        {
            Tag = HaloWrapperTag,
            HorizontalAlignment = element.HorizontalAlignment,
            VerticalAlignment = element.VerticalAlignment,
            Margin = element.Margin,
            MinWidth = element.MinWidth,
            MaxWidth = element.MaxWidth,
            Width = element.Width,
            Height = element.Height,
            Visibility = element.Visibility
        };
        var host = new Border
        {
            Tag = HaloGlyphTag,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0),
            UseLayoutRounding = true
        };

        sp.Children.RemoveAt(idx);
        element.Margin = new Thickness(0);
        wrapper.Children.Add(host);
        wrapper.Children.Add(element);
        sp.Children.Insert(idx, wrapper);

        visibilityToken = element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            wrapper.Visibility = element.Visibility;
        });
        return (wrapper, host);
    }

    /// <summary>
    /// Attaches a pixel-exact GetAlphaMask() micro-outline + silhouette halo to a FontIcon without modifying XAML templates.
    /// Renders a companion TextBlock glyph + halo while hiding the original FontIcon opacity so glyphs never double.
    /// </summary>
    public static void ApplyIconMicroHalo(
        Button? ownerButton,
        FontIcon? icon,
        bool enable,
        bool darkInkOnBright,
        Color? overrideGlyphColor = null,
        bool isCompact = false,
        bool isDisabled = false)
    {
        if (icon == null) return;
        try
        {
            if (!enable || Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                if (s_iconHalos.TryGetValue(icon, out var existing))
                {
                    existing.IsTransitioning = false;
                    existing.OutlineShadow = null;
                    existing.AnchorShadow = null;
                    if (existing.ShadowHost != null)
                    {
                        ElementCompositionPreview.SetElementChildVisual(existing.ShadowHost, null);
                    }
                    if (existing.HaloContainer != null)
                    {
                        existing.HaloContainer.Visibility = Visibility.Collapsed;
                        if (existing.WrapperGrid == null)
                        {
                            existing.ParentGrid?.Children.Remove(existing.HaloContainer);
                            existing.HaloContainer = null;
                            existing.ShadowHost = null;
                            existing.GlyphText = null;
                            existing.ParentGrid = null;
                        }
                    }
                    existing.LastGlyph = null;
                    existing.HasValidMask = false;
                    if (existing.HiddenOriginal)
                    {
                        existing.HiddenOriginal = false;
                        icon.Opacity = 1.0;
                    }
                }
                return;
            }

            Color inkColor = overrideGlyphColor ?? (darkInkOnBright ? DarkInkColor : LightInkColor);
            var entry = s_iconHalos.GetOrCreateValue(icon);
            bool createdContainer = false;

            if (entry.HaloContainer == null || (entry.WrapperGrid == null && entry.ParentGrid != null && !ReferenceEquals(icon.Parent, entry.ParentGrid) && ownerButton == null))
            {
                Grid? targetGrid = icon.Parent as Grid;
                int insertIndex = targetGrid != null ? targetGrid.Children.IndexOf(icon) : -1;
                if (targetGrid == null && icon.Parent is StackPanel sp && !sp.IsItemsHost)
                {
                    var (wrapper, host) = WrapInHaloGrid(sp, icon, out long token);
                    entry.WrapperGrid = wrapper;
                    entry.ParentGrid = wrapper;
                    entry.ShadowHost = host;
                    entry.VisibilityCallbackToken = token;
                    targetGrid = wrapper;
                    insertIndex = 1;
                }
                else if (targetGrid == null && ownerButton != null)
                {
                    targetGrid = FindRootGrid(ownerButton);
                    insertIndex = 0;
                }
                if (targetGrid == null)
                {
                    return;
                }

                var shadowHost = entry.ShadowHost ?? new Border { Tag = HaloGlyphTag, IsHitTestVisible = false };
                var glyphText = new TextBlock
                {
                    Tag = HaloGlyphTag,
                    FontFamily = icon.FontFamily ?? SymbolFontFamily,
                    FontSize = icon.FontSize,
                    Text = icon.Glyph ?? string.Empty,
                    Foreground = new SolidColorBrush(inkColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = icon.Margin,
                    UseLayoutRounding = true,
                    IsHitTestVisible = false
                };
                var container = new Grid
                {
                    Tag = HaloGlyphTag,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                Grid.SetRow(container, Grid.GetRow(icon));
                Grid.SetColumn(container, Grid.GetColumn(icon));
                if (entry.WrapperGrid != null)
                {
                    entry.ParentGrid?.Children.Remove(shadowHost);
                }
                container.Children.Add(shadowHost);
                container.Children.Add(glyphText);

                if (insertIndex >= 0 && insertIndex <= targetGrid.Children.Count)
                {
                    targetGrid.Children.Insert(insertIndex, container);
                }
                else
                {
                    targetGrid.Children.Add(container);
                }

                entry.HaloContainer = container;
                entry.ShadowHost = shadowHost;
                entry.GlyphText = glyphText;
                entry.ParentGrid = targetGrid;
                entry.LastInkColor = inkColor;
                entry.LastGlyph = icon.Glyph;
                entry.HasValidMask = false;
                createdContainer = true;
            }

            if (entry.HaloContainer != null)
            {
                entry.HaloContainer.Visibility = icon.Visibility;
            }

            bool glyphChanged = !string.Equals(entry.LastGlyph, icon.Glyph, StringComparison.Ordinal);
            if (glyphChanged && entry.GlyphText != null)
            {
                entry.GlyphText.Text = icon.Glyph ?? string.Empty;
                entry.LastGlyph = icon.Glyph;
            }
            if (entry.GlyphText != null && Math.Abs(entry.GlyphText.FontSize - icon.FontSize) > 0.1)
            {
                entry.GlyphText.FontSize = icon.FontSize;
            }
            if (entry.GlyphText != null && entry.GlyphText.Margin != icon.Margin)
            {
                entry.GlyphText.Margin = icon.Margin;
            }
            if (entry.ShadowHost != null && entry.GlyphText != null)
            {
                if (glyphChanged && hasSizeImmediate(entry.GlyphText))
                {
                    entry.HasValidMask = false;
                }
                bool hasSize = entry.GlyphText.ActualWidth > 0.5 && entry.GlyphText.ActualHeight > 0.5;
                static bool hasSizeImmediate(TextBlock tb) => tb.ActualWidth > 0.5 && tb.ActualHeight > 0.5;
                bool needsGeometryRebuild = createdContainer ||
                                            entry.IsCompact != isCompact ||
                                            entry.IsDisabled != isDisabled ||
                                            glyphChanged ||
                                            (hasSize && !entry.HasValidMask);
                bool inkChanged = entry.LastDarkInk != darkInkOnBright || entry.TargetInkColor != inkColor;
                entry.IsCompact = isCompact;
                entry.IsDisabled = isDisabled;

                if (needsGeometryRebuild)
                {
                    entry.LastDarkInk = darkInkOnBright;
                    entry.TargetInkColor = inkColor;
                    entry.LastInkColor = inkColor;
                    if (entry.GlyphText.Foreground is SolidColorBrush scb)
                    {
                        if (scb.Color != inkColor) scb.Color = inkColor;
                    }
                    else
                    {
                        entry.GlyphText.Foreground = new SolidColorBrush(inkColor);
                    }

                    if (!hasSize)
                    {
                        entry.HasValidMask = false;
                        SchedulePostLayoutIconRebuild(entry);
                    }
                    else
                    {
                        var (outline, anchor, edgeShadows) = BuildCrispHaloVisual(entry.ShadowHost, entry.GlyphText, darkInkOnBright, isCompact, usesCrossContainerOffset: false, out _, out _);
                        entry.OutlineShadow = outline;
                        entry.AnchorShadow = anchor;
                        entry.EdgeShadows = edgeShadows;
                        entry.HasValidMask = true;
                        StartOrSnapIconTransition(entry, darkInkOnBright, inkColor, snap: true);
                        if (glyphChanged)
                        {
                            SchedulePostLayoutIconRebuild(entry);
                        }
                    }
                }
                else if (inkChanged)
                {
                    StartOrSnapIconTransition(entry, darkInkOnBright, inkColor, snap: !entry.HasValidMask);
                }
            }

            if (icon.Opacity != 0.0)
            {
                entry.HiddenOriginal = true;
                icon.Opacity = 0.0;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void SchedulePostLayoutIconRebuild(IconHaloEntry entry)
    {
        var glyphText = entry.GlyphText;
        if (glyphText == null || entry.PendingLayoutRebuild) return;
        entry.PendingLayoutRebuild = true;

        void PerformRebuild()
        {
            entry.PendingLayoutRebuild = false;
            if (entry.ShadowHost != null && ReferenceEquals(entry.GlyphText, glyphText) &&
                !Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                try
                {
                    var (outline, anchor, edgeShadows) = BuildCrispHaloVisual(entry.ShadowHost, glyphText, entry.LastDarkInk, entry.IsCompact, usesCrossContainerOffset: false, out _, out _);
                    entry.OutlineShadow = outline;
                    entry.AnchorShadow = anchor;
                    entry.EdgeShadows = edgeShadows;
                    entry.HasValidMask = true;
                    ApplyIconHaloBlend(entry, entry.LastDarkInk ? 1f : 0f, entry.TargetInkColor);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }

        if (glyphText.ActualWidth > 0.5 && glyphText.ActualHeight > 0.5 && glyphText.DispatcherQueue != null)
        {
            glyphText.DispatcherQueue.TryEnqueue(PerformRebuild);
            return;
        }

        EventHandler<object>? onLayout = null;
        onLayout = (_, _) =>
        {
            if (glyphText.ActualWidth <= 0.5 || glyphText.ActualHeight <= 0.5) return;
            glyphText.LayoutUpdated -= onLayout;
            PerformRebuild();
        };
        glyphText.LayoutUpdated += onLayout;
    }

    /// <summary>
    /// Attaches a companion static glyph + crisp halo for AnimatedIcon buttons (e.g. Fullscreen Back button)
    /// while hiding the AnimatedIcon only during fullscreen Lumen mode and restoring it cleanly on exit.
    /// </summary>
    public static void ApplyAnimatedIconGlyphHalo(
        Grid? containerGrid,
        FrameworkElement? animatedIcon,
        string glyph,
        double fontSize,
        bool enable,
        bool darkInkOnBright,
        int insertIndex = 1)
    {
        if (animatedIcon == null) return;
        try
        {
            if (!enable || containerGrid == null || Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                if (s_elementGlyphHalos.TryGetValue(animatedIcon, out var existing))
                {
                    if (existing.ShadowHost != null)
                    {
                        ElementCompositionPreview.SetElementChildVisual(existing.ShadowHost, null);
                    }
                    if (existing.HaloContainer != null)
                    {
                        existing.ParentGrid?.Children.Remove(existing.HaloContainer);
                    }
                    existing.HaloContainer = null;
                    existing.ShadowHost = null;
                    existing.GlyphText = null;
                    existing.ParentGrid = null;
                    existing.HasValidMask = false;
                    if (existing.HiddenOriginal)
                    {
                        existing.HiddenOriginal = false;
                        animatedIcon.Opacity = 1.0;
                    }
                }
                return;
            }

            Color inkColor = darkInkOnBright ? DarkInkColor : LightInkColor;
            var entry = s_elementGlyphHalos.GetOrCreateValue(animatedIcon);
            bool createdContainer = false;
            if (entry.HaloContainer == null || !ReferenceEquals(entry.ParentGrid, containerGrid))
            {
                if (entry.HaloContainer != null)
                {
                    if (entry.ShadowHost != null)
                    {
                        ElementCompositionPreview.SetElementChildVisual(entry.ShadowHost, null);
                    }
                    entry.ParentGrid?.Children.Remove(entry.HaloContainer);
                }

                var shadowHost = new Border { Tag = HaloGlyphTag, IsHitTestVisible = false };
                var glyphText = new TextBlock
                {
                    Tag = HaloGlyphTag,
                    FontFamily = SymbolFontFamily,
                    FontSize = fontSize,
                    Text = glyph,
                    Foreground = new SolidColorBrush(inkColor),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                var container = new Grid
                {
                    Tag = HaloGlyphTag,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                };
                container.Children.Add(shadowHost);
                container.Children.Add(glyphText);

                int idx = Math.Clamp(insertIndex, 0, containerGrid.Children.Count);
                containerGrid.Children.Insert(idx, container);

                entry.HaloContainer = container;
                entry.ShadowHost = shadowHost;
                entry.GlyphText = glyphText;
                entry.ParentGrid = containerGrid;
                entry.LastInkColor = inkColor;
                entry.HasValidMask = false;
                createdContainer = true;
            }

            if (entry.ShadowHost != null && entry.GlyphText != null)
            {
                bool hasSize = entry.GlyphText.ActualWidth > 0.5 && entry.GlyphText.ActualHeight > 0.5;
                bool needsGeometryRebuild = createdContainer || (hasSize && !entry.HasValidMask);
                bool inkChanged = entry.LastDarkInk != darkInkOnBright || entry.TargetInkColor != inkColor;
                entry.IsCompact = false;

                if (needsGeometryRebuild)
                {
                    entry.LastDarkInk = darkInkOnBright;
                    entry.TargetInkColor = inkColor;
                    entry.LastInkColor = inkColor;
                    if (entry.GlyphText.Foreground is SolidColorBrush scb)
                    {
                        if (scb.Color != inkColor) scb.Color = inkColor;
                    }
                    else
                    {
                        entry.GlyphText.Foreground = new SolidColorBrush(inkColor);
                    }

                    if (!hasSize)
                    {
                        entry.HasValidMask = false;
                        SchedulePostLayoutIconRebuild(entry);
                    }
                    else
                    {
                        var (outline, anchor, edgeShadows) = BuildCrispHaloVisual(entry.ShadowHost, entry.GlyphText, darkInkOnBright, isCompact: false, usesCrossContainerOffset: false, out _, out _);
                        entry.OutlineShadow = outline;
                        entry.AnchorShadow = anchor;
                        entry.EdgeShadows = edgeShadows;
                        entry.HasValidMask = true;
                        StartOrSnapIconTransition(entry, darkInkOnBright, inkColor, snap: true);
                    }
                }
                else if (inkChanged)
                {
                    StartOrSnapIconTransition(entry, darkInkOnBright, inkColor, snap: !entry.HasValidMask);
                }
            }

            if (animatedIcon.Opacity != 0.0)
            {
                entry.HiddenOriginal = true;
                animatedIcon.Opacity = 0.0;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    /// <summary>
    /// Applies uniform crisp white ink + calibrated dual-layer dark cinema micro-halo across every menu row
    /// (zero dynamic black↔white switching, zero per-row ClientToScreen overhead, zero pane veil).
    /// </summary>
    public static void ApplyMenuPresenterStaticWhiteLegibility(Control? presenter)
    {
        if (presenter == null) return;
        ApplySubtreeLegibility(presenter, enable: true, darkInkOnBright: false, isCompact: true, overrideForeground: true, allowIconHalo: false);
    }

    /// <summary>
    /// Samples each MenuFlyoutItem row individually using a single cached presenter origin per popup pass
    /// so nested menus stay silky smooth without per-row ClientToScreen / AppWindow WinRT overhead.
    /// </summary>
    public static void ApplyMenuPresenterPerRowLegibility(Control? presenter, byte[]? bgra, Rect videoRect)
    {
        if (presenter == null) return;
        try
        {
            Rect presenterRect = default;
            bool hasPresenterRect = bgra != null && TryGetElementRectInRoot(presenter, out presenterRect);
            WalkMenuPresenter(presenter, presenter, presenterRect, hasPresenterRect, bgra, videoRect);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void WalkMenuPresenter(
        DependencyObject node,
        Control presenter,
        Rect presenterRect,
        bool hasPresenterRect,
        byte[]? bgra,
        Rect videoRect)
    {
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (IsHaloElement(child)) continue;
            if (child is FrameworkElement fe && fe.Visibility != Visibility.Visible) continue;

            if (child is MenuFlyoutItemBase item)
            {
                bool rowDarkInk;
                if (bgra != null)
                {
                    var box = s_inkStates.GetOrCreateValue(item);
                    Rect itemRect;
                    bool gotRect = false;
                    if (hasPresenterRect && item.ActualWidth > 0.5 && item.ActualHeight > 0.5)
                    {
                        try
                        {
                            var localRect = item.TransformToVisual(presenter)
                                .TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
                            itemRect = new Rect(
                                presenterRect.X + localRect.X,
                                presenterRect.Y + localRect.Y,
                                localRect.Width,
                                localRect.Height);
                            gotRect = true;
                        }
                        catch
                        {
                            itemRect = default;
                        }
                    }
                    else
                    {
                        gotRect = TryGetElementRectInRoot(item, out itemRect);
                    }

                    if (gotRect)
                    {
                        var stats = SampleRegionLuminanceStats(bgra, 32, 18, itemRect, videoRect);
                        box.IsDarkInk = ResolveAdaptiveInkMode(box.IsDarkInk, stats.EffectiveLuma);
                    }
                    rowDarkInk = box.IsDarkInk;
                }
                else
                {
                    rowDarkInk = GetCachedDarkInk(item);
                }
                ApplySubtreeLegibility(item, enable: true, rowDarkInk, isCompact: true, overrideForeground: true, allowIconHalo: false);
                continue;
            }

            WalkMenuPresenter(child, presenter, presenterRect, hasPresenterRect, bgra, videoRect);
        }
    }

    public static void ApplyPresenterTextLegibility(Control? presenter, bool enable, bool darkInkOnBright) =>
        ApplySubtreeLegibility(presenter, enable, darkInkOnBright, isCompact: true, overrideForeground: enable);

    public static void ApplySubtreeLegibility(
        DependencyObject? root,
        bool enable,
        bool darkInkOnBright,
        bool isCompact = true,
        bool overrideForeground = false,
        bool allowIconHalo = true)
    {
        if (root == null) return;
        try
        {
            WalkSubtree(root, enable, darkInkOnBright, isCompact, overrideForeground, insideCheckedAccent: false, allowIconHalo: allowIconHalo);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    [ThreadStatic]
    private static Stack<List<DependencyObject>>? t_childListPool;

    private static List<DependencyObject> RentChildList(int capacity)
    {
        var pool = t_childListPool ??= new Stack<List<DependencyObject>>();
        if (pool.Count > 0)
        {
            var list = pool.Pop();
            list.Clear();
            return list;
        }
        return new List<DependencyObject>(capacity);
    }

    private static void ReturnChildList(List<DependencyObject> list)
    {
        list.Clear();
        var pool = t_childListPool ??= new Stack<List<DependencyObject>>();
        if (pool.Count < 16)
        {
            pool.Push(list);
        }
    }

    private static void WalkSubtree(
        DependencyObject node,
        bool enable,
        bool darkInkOnBright,
        bool isCompact,
        bool overrideForeground,
        bool insideCheckedAccent,
        bool allowIconHalo)
    {
        int count = VisualTreeHelper.GetChildrenCount(node);
        // Snapshot children first because inserting halo Borders/Wrappers mutates Panel.Children
        var children = RentChildList(count);
        try
        {
            for (int i = 0; i < count; i++)
            {
                children.Add(VisualTreeHelper.GetChild(node, i));
            }

            foreach (var child in children)
            {
                if (IsHaloElement(child)) continue;
                if (child is FrameworkElement fe && fe.Visibility != Visibility.Visible) continue;

                bool childCheckedAccent = insideCheckedAccent ||
                    (child is ToggleButton tbCtrl && tbCtrl.IsChecked == true);

                if (child is TextBlock tb)
                {
                    if (childCheckedAccent)
                    {
                        ApplyInlineTextMicroHalo(tb, enable: false, darkInkOnBright: false, applyOpticalWeightBump: false);
                        continue;
                    }

                    bool isSecondary = tb.FontSize <= 11.5;
                    if (!allowIconHalo)
                    {
                        ApplyInlineTextMicroHalo(
                            tb,
                            enable: enable,
                            darkInkOnBright: darkInkOnBright,
                            applyOpticalWeightBump: false,
                            isCompactLayer: isCompact,
                            overrideForeground: overrideForeground,
                            isSecondaryText: false);
                        continue;
                    }
                    ApplyInlineTextMicroHalo(
                        tb,
                        enable,
                        darkInkOnBright,
                        applyOpticalWeightBump: true,
                        isCompactLayer: isCompact,
                        overrideForeground: overrideForeground,
                        isSecondaryText: isSecondary);
                    continue;
                }

                if (child is FontIcon fi)
                {
                    bool hasExistingHalo = s_iconHalos.TryGetValue(fi, out _);
                    // Preserve hidden template glyphs (e.g., CheckGlyph / RadioCheckGlyph at Opacity=0 on unchecked menu items).
                    if (!allowIconHalo && !hasExistingHalo)
                    {
                        if (overrideForeground && fi.Opacity > 0.01)
                        {
                            var targetIconBrush = GetInkBrush(darkInkOnBright);
                            if (!ReferenceEquals(fi.Foreground, targetIconBrush))
                            {
                                fi.Foreground = targetIconBrush;
                            }
                        }
                        continue;
                    }
                    if (allowIconHalo && fi.Opacity <= 0.01 && !hasExistingHalo)
                    {
                        continue;
                    }
                    if (childCheckedAccent)
                    {
                        ApplyIconMicroHalo(null, fi, enable: false, darkInkOnBright: false);
                        continue;
                    }

                    if (overrideForeground && fi.Opacity > 0.01)
                    {
                        var targetIconBrush = GetInkBrush(darkInkOnBright);
                        if (!ReferenceEquals(fi.Foreground, targetIconBrush))
                        {
                            fi.Foreground = targetIconBrush;
                        }
                    }
                    if (allowIconHalo && (fi.Parent is Grid || fi.Parent is StackPanel))
                    {
                        ApplyIconMicroHalo(null, fi, enable, darkInkOnBright, isCompact: isCompact);
                    }
                    else if (!allowIconHalo)
                    {
                        ApplyIconMicroHalo(null, fi, enable: false, darkInkOnBright: darkInkOnBright);
                    }
                    continue;
                }

                WalkSubtree(child, enable, darkInkOnBright, isCompact, overrideForeground, childCheckedAccent, allowIconHalo);
            }
        }
        finally
        {
            ReturnChildList(children);
        }
    }

    private static void EnsureOwnedTextBrush(TextBlock textBlock, TextHaloEntry entry, bool darkInkOnBright)
    {
        if (!entry.OverrodeForeground)
        {
            entry.OriginalForeground = textBlock.Foreground;
            entry.OverrodeForeground = true;
        }
        if (entry.OwnedInkBrush == null)
        {
            bool useFullWhite = !darkInkOnBright && ActiveEdgeStyle == LumenEdgeStyle.HardFourWayOutline;
            Color initial = (entry.IsSecondaryText && !useFullWhite)
                ? (darkInkOnBright ? DarkSubInkColor : LightSubInkColor)
                : (darkInkOnBright ? DarkInkColor : LightInkColor);
            entry.OwnedInkBrush = new SolidColorBrush(initial);
            entry.CurrentInkBlend = darkInkOnBright ? 1f : 0f;
        }
        if (!ReferenceEquals(textBlock.Foreground, entry.OwnedInkBrush))
        {
            textBlock.Foreground = entry.OwnedInkBrush;
        }
    }

    private static void RestoreTextForegroundIfOverridden(TextBlock textBlock, TextHaloEntry entry)
    {
        if (!entry.OverrodeForeground) return;
        if (entry.OriginalForeground != null)
        {
            textBlock.Foreground = entry.OriginalForeground;
        }
        else
        {
            textBlock.ClearValue(TextBlock.ForegroundProperty);
        }
        entry.OriginalForeground = null;
        entry.OverrodeForeground = false;
        entry.OwnedInkBrush = null;
    }

    private static Color LerpColor(Color a, Color b, float t) =>
        Color.FromArgb(
            (byte)Math.Clamp((int)MathF.Round(a.A + (b.A - a.A) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(a.B + (b.B - a.B) * t), 0, 255));

    private static void ApplyTextHaloBlend(TextBlock textBlock, TextHaloEntry entry, float blend)
    {
        entry.CurrentInkBlend = blend;
        if (entry.OwnedInkBrush != null)
        {
            bool useFullWhite = blend < 0.05f && ActiveEdgeStyle == LumenEdgeStyle.HardFourWayOutline;
            Color ink = (entry.IsSecondaryText && !useFullWhite)
                ? LerpColor(LightSubInkColor, DarkSubInkColor, blend)
                : LerpColor(LightInkColor, DarkInkColor, blend);
            if (entry.OwnedInkBrush.Color != ink) entry.OwnedInkBrush.Color = ink;
        }

        Color haloColor = LerpColor(Colors.Black, Colors.White, blend);
        if (entry.EdgeShadows is { Length: > 0 } edgeShadows)
        {
            float op = entry.IsCompact ? 0.90f : 0.94f;
            foreach (var es in edgeShadows)
            {
                es.Color = haloColor;
                es.Opacity = op;
            }
            return;
        }
        if (entry.OutlineShadow != null)
        {
            float opDark = entry.IsCompact ? 0.90f : 0.94f;
            float opLight = entry.IsCompact ? 0.82f : 0.88f;
            entry.OutlineShadow.Color = haloColor;
            entry.OutlineShadow.Opacity = opDark + (opLight - opDark) * blend;
        }
        if (entry.AnchorShadow != null)
        {
            float opDark = entry.IsCompact ? 0.58f : 0.68f;
            float opLight = entry.IsCompact ? 0.45f : 0.55f;
            entry.AnchorShadow.Color = haloColor;
            entry.AnchorShadow.Opacity = opDark + (opLight - opDark) * blend;
        }
    }

    private static void ApplyIconHaloBlend(IconHaloEntry entry, float blend, Color? inkColorOverride = null)
    {
        entry.CurrentInkBlend = blend;
        if (entry.GlyphText?.Foreground is SolidColorBrush scb)
        {
            Color ink = inkColorOverride ?? LerpColor(entry.StartInkColor, entry.TargetInkColor, blend);
            if (scb.Color != ink) scb.Color = ink;
            entry.LastInkColor = ink;
        }

        Color haloColor = LerpColor(Colors.Black, Colors.White, blend);
        float disabledFactor = entry.IsDisabled ? 0.30f : 1.0f;
        if (entry.EdgeShadows is { Length: > 0 } edgeShadows)
        {
            float op = (entry.IsCompact ? 0.90f : 0.94f) * disabledFactor;
            foreach (var es in edgeShadows)
            {
                es.Color = haloColor;
                es.Opacity = op;
            }
            return;
        }
        if (entry.OutlineShadow != null)
        {
            float opDark = entry.IsCompact ? 0.90f : 0.94f;
            float opLight = entry.IsCompact ? 0.82f : 0.88f;
            entry.OutlineShadow.Color = haloColor;
            entry.OutlineShadow.Opacity = (opDark + (opLight - opDark) * blend) * disabledFactor;
        }
        if (entry.AnchorShadow != null)
        {
            float opDark = entry.IsCompact ? 0.58f : 0.68f;
            float opLight = entry.IsCompact ? 0.45f : 0.55f;
            entry.AnchorShadow.Color = haloColor;
            entry.AnchorShadow.Opacity = (opDark + (opLight - opDark) * blend) * disabledFactor;
        }
    }

    private static void StartOrSnapTextTransition(TextBlock textBlock, TextHaloEntry entry, bool targetDarkInk, bool snap)
    {
        entry.LastDarkInk = targetDarkInk;
        float targetBlend = targetDarkInk ? 1f : 0f;
        if (snap || !ThemeHelper.IsAnimationEnabled || MathF.Abs(entry.CurrentInkBlend - targetBlend) < 0.01f)
        {
            entry.IsTransitioning = false;
            ApplyTextHaloBlend(textBlock, entry, targetBlend);
            return;
        }

        entry.StartInkBlend = entry.CurrentInkBlend;
        entry.TransitionStartTicks = Environment.TickCount64;
        if (!entry.IsTransitioning)
        {
            entry.IsTransitioning = true;
            s_activeTextTransitions.Add((new WeakReference<TextBlock>(textBlock), entry));
            EnsureInkTransitionTimerRunning();
        }
    }

    private static void StartOrSnapIconTransition(IconHaloEntry entry, bool targetDarkInk, Color targetInkColor, bool snap)
    {
        entry.LastDarkInk = targetDarkInk;
        entry.TargetInkColor = targetInkColor;
        float targetBlend = targetDarkInk ? 1f : 0f;
        if (snap || !ThemeHelper.IsAnimationEnabled || entry.GlyphText == null ||
            (MathF.Abs(entry.CurrentInkBlend - targetBlend) < 0.01f && entry.LastInkColor == targetInkColor))
        {
            entry.IsTransitioning = false;
            entry.StartInkColor = targetInkColor;
            ApplyIconHaloBlend(entry, targetBlend, targetInkColor);
            return;
        }

        entry.StartInkBlend = entry.CurrentInkBlend;
        entry.StartInkColor = entry.LastInkColor;
        entry.TransitionStartTicks = Environment.TickCount64;
        if (!entry.IsTransitioning)
        {
            entry.IsTransitioning = true;
            s_activeIconTransitions.Add((new WeakReference<IconHaloEntry>(entry), new WeakReference<TextBlock>(entry.GlyphText)));
            EnsureInkTransitionTimerRunning();
        }
    }

    private static void EnsureInkTransitionTimerRunning()
    {
        var dq = App.MainDispatcher ?? Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (dq == null) return;
        if (s_inkTransitionTimer == null)
        {
            s_inkTransitionTimer = dq.CreateTimer();
            s_inkTransitionTimer.Interval = TimeSpan.FromMilliseconds(16);
            s_inkTransitionTimer.IsRepeating = true;
            s_inkTransitionTimer.Tick += OnInkTransitionTimerTick;
        }
        if (!s_inkTransitionTimer.IsRunning)
        {
            s_inkTransitionTimer.Start();
        }
    }

    private static void OnInkTransitionTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        long now = Environment.TickCount64;

        for (int i = s_activeTextTransitions.Count - 1; i >= 0; i--)
        {
            var (tbRef, entry) = s_activeTextTransitions[i];
            if (!entry.IsTransitioning || !tbRef.TryGetTarget(out var tb) || !tb.IsLoaded)
            {
                entry.IsTransitioning = false;
                s_activeTextTransitions.RemoveAt(i);
                continue;
            }

            float u = (float)Math.Clamp((now - entry.TransitionStartTicks) / InkTransitionDurationMs, 0.0, 1.0);
            float eased = 1f - MathF.Pow(1f - u, 3f);
            float targetBlend = entry.LastDarkInk ? 1f : 0f;
            float blend = entry.StartInkBlend + (targetBlend - entry.StartInkBlend) * eased;
            ApplyTextHaloBlend(tb, entry, blend);
            if (u >= 1f)
            {
                entry.IsTransitioning = false;
                s_activeTextTransitions.RemoveAt(i);
            }
        }

        for (int i = s_activeIconTransitions.Count - 1; i >= 0; i--)
        {
            var (entryRef, glyphRef) = s_activeIconTransitions[i];
            if (!entryRef.TryGetTarget(out var entry) || !entry.IsTransitioning ||
                !glyphRef.TryGetTarget(out var glyph) || !glyph.IsLoaded)
            {
                if (entryRef.TryGetTarget(out var deadEntry)) deadEntry.IsTransitioning = false;
                s_activeIconTransitions.RemoveAt(i);
                continue;
            }

            float u = (float)Math.Clamp((now - entry.TransitionStartTicks) / InkTransitionDurationMs, 0.0, 1.0);
            float eased = 1f - MathF.Pow(1f - u, 3f);
            float targetBlend = entry.LastDarkInk ? 1f : 0f;
            float blend = entry.StartInkBlend + (targetBlend - entry.StartInkBlend) * eased;
            Color ink = LerpColor(entry.StartInkColor, entry.TargetInkColor, eased);
            ApplyIconHaloBlend(entry, blend, ink);
            if (u >= 1f)
            {
                entry.IsTransitioning = false;
                s_activeIconTransitions.RemoveAt(i);
            }
        }

        if (s_activeTextTransitions.Count == 0 && s_activeIconTransitions.Count == 0)
        {
            s_inkTransitionTimer?.Stop();
        }
    }

    private static (DropShadow Outline, DropShadow Anchor, DropShadow[]? EdgeShadows) BuildCrispHaloVisual(
        Border shadowHost,
        TextBlock textBlock,
        bool darkInkOnBright,
        bool isCompact,
        bool usesCrossContainerOffset,
        out ContainerVisual visualContainer,
        out Point relativeOffset)
    {
        var targetVisual = ElementCompositionPreview.GetElementVisual(textBlock);
        var hostVisual = ElementCompositionPreview.GetElementVisual(shadowHost);
        var compositor = targetVisual.Compositor;
        var mask = textBlock.GetAlphaMask();
        Color haloColor = darkInkOnBright ? Colors.White : Colors.Black;

        var container = compositor.CreateContainerVisual();
        visualContainer = container;
        relativeOffset = default;
        var sizeAnimContainer = compositor.CreateExpressionAnimation("target.Size");
        sizeAnimContainer.SetReferenceParameter("target", targetVisual);
        container.StartAnimation("Size", sizeAnimContainer);

        // ShadowHost is always stretched to the full Grid slot with Margin(0) and NaN size
        // so it never collapses to a 0x0 point at Center/Right/Bottom. Always track the exact
        // offset from host origin to textBlock origin so centered/aligned labels stay locked.
        if (usesCrossContainerOffset)
        {
            if (TryGetRelativeOffset(textBlock, shadowHost, out relativeOffset))
            {
                container.Offset = new Vector3((float)relativeOffset.X, (float)relativeOffset.Y, 0f);
            }
            else
            {
                container.Offset = Vector3.Zero;
            }
        }
        else
        {
            var offsetAnimContainer = compositor.CreateExpressionAnimation("target.Offset - host.Offset");
            offsetAnimContainer.SetReferenceParameter("target", targetVisual);
            offsetAnimContainer.SetReferenceParameter("host", hostVisual);
            container.StartAnimation("Offset", offsetAnimContainer);
        }

        DropShadow AddShadowLayer(float blurRadius, float offsetX, float offsetY, float opacity, bool atTop)
        {
            var shadow = compositor.CreateDropShadow();
            shadow.Color = haloColor;
            shadow.BlurRadius = blurRadius;
            shadow.Offset = new Vector3(offsetX, offsetY, 0f);
            shadow.Opacity = opacity;
            shadow.Mask = mask;

            var sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = shadow;
            var sizeAnim = compositor.CreateExpressionAnimation("target.Size");
            sizeAnim.SetReferenceParameter("target", targetVisual);
            sprite.StartAnimation("Size", sizeAnim);
            if (atTop) container.Children.InsertAtTop(sprite);
            else container.Children.InsertAtBottom(sprite);
            return shadow;
        }

        double fs = textBlock.FontSize;
        if (ActiveEdgeStyle == LumenEdgeStyle.HardFourWayOutline && !darkInkOnBright)
        {
            // Crisp 4-cardinal black casing encasing every letter (cinema-subtitle sharpness).
            float d = fs <= 12.0 ? 0.60f : (fs >= 22.0 ? 0.95f : 0.75f);
            float op = isCompact ? 0.90f : 0.94f;
            var left = AddShadowLayer(0.35f, -d, 0f, op, atTop: true);
            var right = AddShadowLayer(0.35f, d, 0f, op, atTop: true);
            var top = AddShadowLayer(0.35f, 0f, -d, op, atTop: true);
            var bottom = AddShadowLayer(0.35f, 0f, d, op, atTop: true);
            ElementCompositionPreview.SetElementChildVisual(shadowHost, container);
            return (left, bottom, new[] { left, right, top, bottom });
        }

        // Fallback tight 2-layer cinema micro-halo.
        float sizeScale = fs >= 22.0 ? 1.2f : (fs <= 10.0 ? 0.65f : 1.0f);
        float outlineBlur = (isCompact ? 0.95f : 1.15f) * sizeScale;
        float outlineOpacity = isCompact
            ? (darkInkOnBright ? 0.56f : 0.60f)
            : (darkInkOnBright ? 0.62f : 0.66f);
        var outlineShadow = AddShadowLayer(outlineBlur, 0f, 0f, outlineOpacity, atTop: true);

        var anchorShadow = AddShadowLayer(
            blurRadius: (isCompact ? 2.2f : 2.6f) * sizeScale,
            offsetX: 0f,
            offsetY: 0.75f * sizeScale,
            opacity: isCompact ? (darkInkOnBright ? 0.30f : 0.35f) : (darkInkOnBright ? 0.36f : 0.40f),
            atTop: false);

        ElementCompositionPreview.SetElementChildVisual(shadowHost, container);
        return (outlineShadow, anchorShadow, null);
    }

    private static Grid? FindRootGrid(DependencyObject element)
    {
        int count = VisualTreeHelper.GetChildrenCount(element);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is Grid g)
            {
                return g;
            }
            var found = FindRootGrid(child);
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    private static FontFamily SymbolFontFamily =>
        Application.Current?.Resources.TryGetValue("SymbolThemeFontFamily", out var sf) == true && sf is FontFamily ff
            ? ff
            : new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
}
