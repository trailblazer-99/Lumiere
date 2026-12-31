using System;
using System.Collections.Generic;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Reusable ILumenScrollSceneSource adapter that mirrors realized virtualized items
/// (ListView, GridView, ItemsRepeater, or ScrollViewer card panels) into LumenUiSceneCompositor
/// with O(visible) bounded extraction and zero RenderTargetBitmap rasterization during scroll.
/// </summary>
public sealed class LumenPageSceneHost : ILumenScrollSceneSource, IDisposable
{
    private const double VirtualizationRefreshStepDip = 96.0;
    private const int VirtualizationPaddingItems = 6;
    private const int MaxExtractedContainers = 64;

    private readonly FrameworkElement _pageRoot;
    private readonly FrameworkElement _host;
    private readonly Func<FrameworkElement?> _getActiveTarget;
    private readonly List<LumenSceneItem> _cachedItems = new();

    private ScrollViewer? _hookedScrollViewer;
    private FrameworkElement? _lastTarget;
    private bool _isAttached;
    private bool _dirty = true;
    private bool _cachedIsLight;
    private long _contentRevision = 1;
    private double _lastBuiltScrollX = double.NaN;
    private double _lastBuiltScrollY = double.NaN;
    private double _lastBuiltHostW = -1.0;
    private double _lastBuiltHostH = -1.0;
    private double _lastBuiltHostOriginX = double.NaN;

    public LumenPageSceneHost(
        FrameworkElement pageRoot,
        FrameworkElement host,
        Func<FrameworkElement?> getActiveTarget)
    {
        _pageRoot = pageRoot ?? throw new ArgumentNullException(nameof(pageRoot));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _getActiveTarget = getActiveTarget ?? throw new ArgumentNullException(nameof(getActiveTarget));
    }

    public void Attach()
    {
        _isAttached = true;
        _dirty = true;
        _contentRevision++;
        RebindActiveScrollViewer();
        LumenUiBackdropService.Instance.SetSceneSource(this);
    }

    public void Detach()
    {
        _isAttached = false;
        UnhookScrollViewer();
        _cachedItems.Clear();
        _lastTarget = null;
        LumenUiBackdropService.Instance.ClearSceneSource(this);
    }

    public void MarkDirty()
    {
        _dirty = true;
        _contentRevision++;
        if (_isAttached)
        {
            RebindActiveScrollViewer();
            LumenUiBackdropService.Instance.NotifySceneSourceDirty(this);
        }
    }

    public void RebindActiveScrollViewer()
    {
        if (!_isAttached)
        {
            return;
        }

        FrameworkElement? target = _getActiveTarget();
        ScrollViewer? nextSv = ResolveScrollViewer(target);
        if (!ReferenceEquals(nextSv, _hookedScrollViewer))
        {
            UnhookScrollViewer();
            _hookedScrollViewer = nextSv;
            if (_hookedScrollViewer != null)
            {
                _hookedScrollViewer.ViewChanging += OnScrollViewerViewChanging;
                _hookedScrollViewer.ViewChanged += OnScrollViewerViewChanged;
            }
            _dirty = true;
            _contentRevision++;
        }
        _lastTarget = target;
    }

    private void UnhookScrollViewer()
    {
        if (_hookedScrollViewer != null)
        {
            _hookedScrollViewer.ViewChanging -= OnScrollViewerViewChanging;
            _hookedScrollViewer.ViewChanged -= OnScrollViewerViewChanged;
            _hookedScrollViewer = null;
        }
    }

    private void OnScrollViewerViewChanging(object? sender, ScrollViewerViewChangingEventArgs e)
    {
        if (!_isAttached || sender is not ScrollViewer sv || !LumenUiBackdropService.Instance.IsThemeActive)
        {
            return;
        }
        if (Math.Abs(sv.VerticalOffset - _lastBuiltScrollY) >= VirtualizationRefreshStepDip ||
            Math.Abs(sv.HorizontalOffset - _lastBuiltScrollX) >= VirtualizationRefreshStepDip)
        {
            _dirty = true;
            _contentRevision++;
        }
        LumenUiBackdropService.Instance.NotifyInteractionMoving(sv);
    }

    private void OnScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_isAttached || sender is not ScrollViewer sv || !LumenUiBackdropService.Instance.IsThemeActive)
        {
            return;
        }
        if (!e.IsIntermediate)
        {
            _dirty = true;
            _contentRevision++;
            LumenUiBackdropService.Instance.NotifyScrollSettled(sv);
        }
    }

    public void MarkLayoutDirty()
    {
        _dirty = true;
        _contentRevision++;
    }

    public bool TryBuildLumenSceneFrame(out LumenSceneFrame frame)
    {
        frame = default;
        if (!_isAttached || !_pageRoot.IsLoaded || !_host.IsLoaded ||
            _host.ActualWidth < 4 || _host.ActualHeight < 4)
        {
            return false;
        }

        FrameworkElement? target = _getActiveTarget();
        if (!ReferenceEquals(target, _lastTarget))
        {
            RebindActiveScrollViewer();
            _dirty = true;
            _contentRevision++;
        }

        ScrollViewer? sv = _hookedScrollViewer ?? ResolveScrollViewer(target);
        if (sv == null || !sv.IsLoaded)
        {
            return false;
        }

        if (!ReferenceEquals(sv, _hookedScrollViewer))
        {
            UnhookScrollViewer();
            _hookedScrollViewer = sv;
            _hookedScrollViewer.ViewChanging += OnScrollViewerViewChanging;
            _hookedScrollViewer.ViewChanged += OnScrollViewerViewChanged;
        }

        FrameworkElement? contentRoot = sv.Content as FrameworkElement ?? target;
        if (contentRoot == null || !contentRoot.IsLoaded)
        {
            return false;
        }

        bool paletteLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        double scrollX = sv.HorizontalOffset;
        double scrollY = sv.VerticalOffset;
        double hostW = _host.ActualWidth;
        double hostH = _host.ActualHeight;

        try
        {
            Point hostOrigin = _host.TransformToVisual(null).TransformPoint(new Point(0, 0));
            bool movedFar = double.IsNaN(_lastBuiltScrollY) ||
                            Math.Abs(scrollY - _lastBuiltScrollY) >= VirtualizationRefreshStepDip ||
                            Math.Abs(scrollX - _lastBuiltScrollX) >= VirtualizationRefreshStepDip ||
                            Math.Abs(hostW - _lastBuiltHostW) > 0.5 ||
                            Math.Abs(hostH - _lastBuiltHostH) > 0.5 ||
                            double.IsNaN(_lastBuiltHostOriginX) ||
                            Math.Abs(hostOrigin.X - _lastBuiltHostOriginX) > 0.5;

            if (_dirty || paletteLight != _cachedIsLight || movedFar)
            {
                _cachedIsLight = paletteLight;
                _dirty = false;
                _lastBuiltScrollX = scrollX;
                _lastBuiltScrollY = scrollY;
                _lastBuiltHostW = hostW;
                _lastBuiltHostH = hostH;
                _lastBuiltHostOriginX = hostOrigin.X;
                _contentRevision++;
                RebuildItems(target, sv, contentRoot, paletteLight);
            }

            Point contentOrigin = contentRoot.TransformToVisual(_host).TransformPoint(new Point(0, 0));
            frame = new LumenSceneFrame(
                hostOrigin.X,
                hostOrigin.Y,
                hostW,
                hostH,
                contentOrigin.X + scrollX,
                contentOrigin.Y + scrollY,
                scrollX,
                scrollY,
                0, 0, 0, 0,
                _cachedItems,
                _contentRevision);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void RebuildItems(FrameworkElement? target, ScrollViewer sv, FrameworkElement contentRoot, bool isLight)
    {
        _cachedItems.Clear();

        var palette = new ScenePalette(
            TitleR: isLight ? (byte)24 : (byte)255,
            TitleG: isLight ? (byte)24 : (byte)255,
            TitleB: isLight ? (byte)26 : (byte)255,
            SubR: isLight ? (byte)96 : (byte)190,
            SubG: isLight ? (byte)96 : (byte)194,
            SubB: isLight ? (byte)104 : (byte)204,
            CardR: isLight ? (byte)230 : (byte)32,
            CardG: isLight ? (byte)232 : (byte)34,
            CardB: isLight ? (byte)238 : (byte)42,
            StrokeR: isLight ? (byte)0 : (byte)255,
            StrokeG: isLight ? (byte)0 : (byte)255,
            StrokeB: isLight ? (byte)0 : (byte)255,
            StrokeA: isLight ? (byte)22 : (byte)26);

        if (target is ListViewBase lvb)
        {
            ExtractListViewBaseItems(lvb, contentRoot, palette);
        }
        else if (target is ItemsRepeater repeater)
        {
            ExtractRepeaterItems(repeater, contentRoot, palette);
        }
        else
        {
            ExtractCardElementsFromSubtree(contentRoot, contentRoot, palette, depth: 0);
        }

        _ = sv;
    }

    private void ExtractListViewBaseItems(ListViewBase lvb, FrameworkElement contentRoot, ScenePalette palette)
    {
        int count = lvb.Items.Count;
        if (count <= 0)
        {
            return;
        }

        int start = 0;
        int end = Math.Min(count - 1, MaxExtractedContainers - 1);
        if (lvb.ItemsPanelRoot is ItemsWrapGrid wrap && wrap.FirstVisibleIndex >= 0 && wrap.LastVisibleIndex >= wrap.FirstVisibleIndex)
        {
            start = Math.Max(0, wrap.FirstVisibleIndex - VirtualizationPaddingItems);
            end = Math.Min(count - 1, wrap.LastVisibleIndex + VirtualizationPaddingItems);
        }
        else if (lvb.ItemsPanelRoot is ItemsStackPanel stack && stack.FirstVisibleIndex >= 0 && stack.LastVisibleIndex >= stack.FirstVisibleIndex)
        {
            start = Math.Max(0, stack.FirstVisibleIndex - VirtualizationPaddingItems);
            end = Math.Min(count - 1, stack.LastVisibleIndex + VirtualizationPaddingItems);
        }

        int extracted = 0;
        for (int i = start; i <= end && extracted < MaxExtractedContainers; i++)
        {
            if (lvb.ContainerFromIndex(i) is FrameworkElement container && container.Visibility == Visibility.Visible && container.ActualHeight > 1)
            {
                if (TryExtractContainer(container, contentRoot, palette, allowCardFillOnly: false))
                {
                    extracted++;
                }
            }
        }
    }

    private void ExtractRepeaterItems(ItemsRepeater repeater, FrameworkElement contentRoot, ScenePalette palette)
    {
        if (repeater.ItemsSourceView == null)
        {
            return;
        }

        int count = repeater.ItemsSourceView.Count;
        int extracted = 0;
        for (int i = 0; i < count && extracted < MaxExtractedContainers; i++)
        {
            if (repeater.TryGetElement(i) is FrameworkElement el && el.Visibility == Visibility.Visible && el.ActualHeight > 1)
            {
                if (TryExtractContainer(el, contentRoot, palette, allowCardFillOnly: false))
                {
                    extracted++;
                }
            }
        }
    }

    private void ExtractCardElementsFromSubtree(DependencyObject node, FrameworkElement contentRoot, ScenePalette palette, int depth)
    {
        if (depth > 8 || _cachedItems.Count >= MaxExtractedContainers * 3)
        {
            return;
        }

        if (node is UIElement ui && (ui.Visibility != Visibility.Visible || ui.Opacity <= 0.01))
        {
            return;
        }

        if (node is MediaCard mc)
        {
            TryExtractMediaCard(mc, contentRoot, palette);
            return;
        }

        if (node is Border b && b.ActualWidth >= 120 && b.ActualHeight >= 60 && b.CornerRadius.TopLeft >= 6)
        {
            TryExtractContainer(b, contentRoot, palette, allowCardFillOnly: true);
            return;
        }

        int children = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < children; i++)
        {
            ExtractCardElementsFromSubtree(VisualTreeHelper.GetChild(node, i), contentRoot, palette, depth + 1);
        }
    }

    private bool TryExtractContainer(FrameworkElement container, FrameworkElement contentRoot, ScenePalette palette, bool allowCardFillOnly)
    {
        if (container.Visibility != Visibility.Visible || container.Opacity <= 0.01)
        {
            return false;
        }

        MediaCard? card = FindFirstDescendant<MediaCard>(container, maxDepth: 4);
        if (card != null)
        {
            return TryExtractMediaCard(card, contentRoot, palette);
        }

        Image? img = FindLargestVisibleImage(container, maxDepth: 6);
        bool addedAny = false;

        if (img != null && img.ActualWidth >= 24 && img.ActualHeight >= 24)
        {
            try
            {
                Point imgPt = img.TransformToVisual(contentRoot).TransformPoint(new Point(0, 0));
                double radius = ResolveImageCornerRadius(img);
                string? uri = (img.Source as BitmapImage)?.UriSource?.AbsoluteUri;
                _cachedItems.Add(new LumenSceneItem(
                    LumenScenePrimitiveKind.RoundedCard,
                    imgPt.X, imgPt.Y, img.ActualWidth, img.ActualHeight, radius,
                    uri, uri, null, 0f, false,
                    palette.CardR, palette.CardG, palette.CardB, 255,
                    palette.StrokeR, palette.StrokeG, palette.StrokeB, palette.StrokeA,
                    ImageHeight: img.ActualHeight));
                addedAny = true;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        else if (allowCardFillOnly && container is Border border && border.ActualWidth >= 60 && border.ActualHeight >= 40)
        {
            try
            {
                Point pt = border.TransformToVisual(contentRoot).TransformPoint(new Point(0, 0));
                _cachedItems.Add(new LumenSceneItem(
                    LumenScenePrimitiveKind.RoundedCard,
                    pt.X, pt.Y, border.ActualWidth, border.ActualHeight, border.CornerRadius.TopLeft,
                    null, null, null, 0f, false,
                    palette.CardR, palette.CardG, palette.CardB, 220,
                    palette.StrokeR, palette.StrokeG, palette.StrokeB, palette.StrokeA,
                    ImageHeight: border.ActualHeight));
                addedAny = true;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        int textAdded = 0;
        AddVisibleTextBlocks(container, contentRoot, palette, ref textAdded, maxDepth: 6);
        return addedAny || textAdded > 0;
    }

    private bool TryExtractMediaCard(MediaCard card, FrameworkElement contentRoot, ScenePalette palette)
    {
        if (card.Visibility != Visibility.Visible || card.Opacity <= 0.01 || card.ActualWidth <= 1 || card.ActualHeight <= 1)
        {
            return false;
        }

        try
        {
            Point pt = card.TransformToVisual(contentRoot).TransformPoint(new Point(0, 0));
            double cw = card.CardWidth > 1 ? card.CardWidth : card.ActualWidth;
            double ch = card.CardHeight > 1 ? card.CardHeight : card.ActualHeight;
            string? imgUri = ResolveCardImageUri(card);
            string? imgKey = !string.IsNullOrWhiteSpace(imgUri) ? imgUri : (card.Item?.SourcePath ?? card.Item?.FilePath ?? card.Title);

            _cachedItems.Add(new LumenSceneItem(
                LumenScenePrimitiveKind.RoundedCard,
                pt.X, pt.Y, cw, ch, 8.0,
                imgKey, imgUri, null, 0f, false,
                palette.CardR, palette.CardG, palette.CardB, 255,
                palette.StrokeR, palette.StrokeG, palette.StrokeB, palette.StrokeA,
                ImageHeight: ch));

            if (!string.IsNullOrWhiteSpace(card.Title))
            {
                _cachedItems.Add(new LumenSceneItem(
                    LumenScenePrimitiveKind.TextLine,
                    pt.X, pt.Y + ch + 8.0, cw, 20.0, 0.0,
                    null, null, card.Title, 14f, true,
                    palette.TitleR, palette.TitleG, palette.TitleB, 245, 0, 0, 0, 0));
            }

            if (!string.IsNullOrWhiteSpace(card.Subtitle))
            {
                _cachedItems.Add(new LumenSceneItem(
                    LumenScenePrimitiveKind.TextLine,
                    pt.X, pt.Y + ch + 30.0, cw, 18.0, 0.0,
                    null, null, card.Subtitle, 12f, false,
                    palette.SubR, palette.SubG, palette.SubB, 225, 0, 0, 0, 0));
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void AddVisibleTextBlocks(DependencyObject node, FrameworkElement contentRoot, ScenePalette palette, ref int textAdded, int maxDepth, int depth = 0)
    {
        if (textAdded >= 3 || depth > maxDepth)
        {
            return;
        }

        if (node is UIElement ui && (ui.Visibility != Visibility.Visible || ui.Opacity <= 0.01))
        {
            return;
        }

        if (node is TextBlock tb &&
            tb.ActualWidth >= 16 &&
            tb.ActualHeight >= 10 &&
            !string.IsNullOrWhiteSpace(tb.Text))
        {
            try
            {
                Point pt = tb.TransformToVisual(contentRoot).TransformPoint(new Point(0, 0));
                bool isPrimary = textAdded == 0;
                float fontSize = (float)Math.Clamp(tb.FontSize, 10.0, 28.0);
                bool isSemiBold = tb.FontWeight.Weight >= 600;
                _cachedItems.Add(new LumenSceneItem(
                    LumenScenePrimitiveKind.TextLine,
                    pt.X, pt.Y, tb.ActualWidth, Math.Max(12.0, tb.ActualHeight), 0.0,
                    null, null, tb.Text, fontSize, isSemiBold,
                    isPrimary ? palette.TitleR : palette.SubR,
                    isPrimary ? palette.TitleG : palette.SubG,
                    isPrimary ? palette.TitleB : palette.SubB,
                    isPrimary ? (byte)240 : (byte)210,
                    0, 0, 0, 0));
                textAdded++;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            return;
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count && textAdded < 3; i++)
        {
            AddVisibleTextBlocks(VisualTreeHelper.GetChild(node, i), contentRoot, palette, ref textAdded, maxDepth, depth + 1);
        }
    }

    private static string? ResolveCardImageUri(MediaCard card)
    {
        if (card.DisplayImage is BitmapImage bi && bi.UriSource != null)
        {
            return bi.UriSource.AbsoluteUri;
        }
        if (!string.IsNullOrWhiteSpace(card.PosterUrl)) return card.PosterUrl;
        if (!string.IsNullOrWhiteSpace(card.Item?.PosterUrl)) return card.Item.PosterUrl;
        if (!string.IsNullOrWhiteSpace(card.BackdropUrl)) return card.BackdropUrl;
        if (!string.IsNullOrWhiteSpace(card.Item?.BackdropUrl)) return card.Item.BackdropUrl;
        return null;
    }

    private static double ResolveImageCornerRadius(Image img)
    {
        DependencyObject? cur = VisualTreeHelper.GetParent(img);
        for (int i = 0; i < 3 && cur != null; i++)
        {
            if (cur is Border b && b.CornerRadius.TopLeft > 0)
            {
                return b.CornerRadius.TopLeft;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        return Math.Min(img.ActualWidth, img.ActualHeight) < 64 ? 4.0 : 8.0;
    }

    private static ScrollViewer? ResolveScrollViewer(FrameworkElement? element)
    {
        if (element == null)
        {
            return null;
        }
        if (element is ScrollViewer sv)
        {
            return sv;
        }
        return FindPreferredScrollViewer(element, maxDepth: 4) ?? FindFirstDescendant<ScrollViewer>(element, maxDepth: 4);
    }

    private static ScrollViewer? FindPreferredScrollViewer(DependencyObject root, int maxDepth, int depth = 0)
    {
        if (depth > maxDepth)
        {
            return null;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv && sv.VerticalScrollMode != ScrollMode.Disabled)
            {
                return sv;
            }
            ScrollViewer? nested = FindPreferredScrollViewer(child, maxDepth, depth + 1);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    private static T? FindFirstDescendant<T>(DependencyObject root, int maxDepth, int depth = 0) where T : DependencyObject
    {
        if (depth > maxDepth)
        {
            return null;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }
            T? nested = FindFirstDescendant<T>(child, maxDepth, depth + 1);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    private static Image? FindLargestVisibleImage(DependencyObject root, int maxDepth, int depth = 0)
    {
        if (depth > maxDepth)
        {
            return null;
        }
        Image? best = null;
        double bestArea = 0.0;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement ui && (ui.Visibility != Visibility.Visible || ui.Opacity <= 0.01))
            {
                continue;
            }
            if (child is Image img)
            {
                double area = img.ActualWidth * img.ActualHeight;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = img;
                }
            }
            Image? nested = FindLargestVisibleImage(child, maxDepth, depth + 1);
            if (nested != null)
            {
                double area = nested.ActualWidth * nested.ActualHeight;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = nested;
                }
            }
        }
        return best;
    }

    public void Dispose() => Detach();

    private readonly record struct ScenePalette(
        byte TitleR, byte TitleG, byte TitleB,
        byte SubR, byte SubG, byte SubB,
        byte CardR, byte CardG, byte CardB,
        byte StrokeR, byte StrokeG, byte StrokeB, byte StrokeA);
}
