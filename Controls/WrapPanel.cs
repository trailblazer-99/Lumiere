using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// A lightweight responsive WinUI 3 panel that positions child elements sequentially
/// from left to right and wraps onto new rows when horizontal space is exceeded.
/// </summary>
public sealed class WrapPanel : Panel
{
    private const double WrapEpsilon = 0.6;

    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(
            nameof(HorizontalSpacing),
            typeof(double),
            typeof(WrapPanel),
            new PropertyMetadata(0.0, OnSpacingChanged));

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(
            nameof(VerticalSpacing),
            typeof(double),
            typeof(WrapPanel),
            new PropertyMetadata(0.0, OnSpacingChanged));

    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    private static void OnSpacingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is WrapPanel panel)
        {
            panel.InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsNaN(availableSize.Width) || double.IsPositiveInfinity(availableSize.Width) ? double.MaxValue : Math.Max(0, availableSize.Width);
        double hSpacing = double.IsFinite(HorizontalSpacing) ? Math.Max(0, HorizontalSpacing) : 0;
        double vSpacing = double.IsFinite(VerticalSpacing) ? Math.Max(0, VerticalSpacing) : 0;
        var childConstraint = new Size(
            double.IsNaN(availableSize.Width) || double.IsPositiveInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width),
            double.IsNaN(availableSize.Height) || double.IsPositiveInfinity(availableSize.Height) ? double.PositiveInfinity : Math.Max(0, availableSize.Height));

        double totalWidth = 0;
        double totalHeight = 0;
        double rowWidth = 0;
        double rowHeight = 0;
        bool rowHasItems = false;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            child.Measure(childConstraint);
            var desired = child.DesiredSize;
            double dw = double.IsFinite(desired.Width) ? Math.Max(0, desired.Width) : 0;
            double dh = double.IsFinite(desired.Height) ? Math.Max(0, desired.Height) : 0;
            double nextX = rowHasItems ? rowWidth + hSpacing + dw : dw;

            if (rowHasItems && nextX > maxWidth + WrapEpsilon)
            {
                totalWidth = Math.Max(totalWidth, rowWidth);
                totalHeight += rowHeight + vSpacing;
                rowWidth = dw;
                rowHeight = dh;
            }
            else
            {
                rowWidth = nextX;
                rowHeight = Math.Max(rowHeight, dh);
                rowHasItems = true;
            }
        }

        if (rowHasItems)
        {
            totalWidth = Math.Max(totalWidth, rowWidth);
            totalHeight += rowHeight;
        }

        return new Size(totalWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double maxWidth = double.IsNaN(finalSize.Width) || double.IsPositiveInfinity(finalSize.Width) ? double.MaxValue : Math.Max(0, finalSize.Width);
        double hSpacing = double.IsFinite(HorizontalSpacing) ? Math.Max(0, HorizontalSpacing) : 0;
        double vSpacing = double.IsFinite(VerticalSpacing) ? Math.Max(0, VerticalSpacing) : 0;

        double rowY = 0;
        double rowWidth = 0;
        double rowHeight = 0;
        int rowStart = 0;
        bool rowHasItems = false;

        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            var desired = child.DesiredSize;
            double dw = double.IsFinite(desired.Width) ? Math.Max(0, desired.Width) : 0;
            double dh = double.IsFinite(desired.Height) ? Math.Max(0, desired.Height) : 0;
            double nextX = rowHasItems ? rowWidth + hSpacing + dw : dw;

            if (rowHasItems && nextX > maxWidth + WrapEpsilon)
            {
                ArrangeRow(rowStart, i, rowY, rowHeight, hSpacing);
                rowY += rowHeight + vSpacing;
                rowStart = i;
                rowWidth = dw;
                rowHeight = dh;
            }
            else
            {
                rowWidth = nextX;
                rowHeight = Math.Max(rowHeight, dh);
                rowHasItems = true;
            }
        }

        if (rowHasItems)
        {
            ArrangeRow(rowStart, Children.Count, rowY, rowHeight, hSpacing);
        }

        return finalSize;
    }

    private void ArrangeRow(int startIndex, int endExclusive, double rowY, double rowHeight, double hSpacing)
    {
        double x = 0;
        bool placedAny = false;

        for (int i = startIndex; i < endExclusive; i++)
        {
            var child = Children[i];
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            if (placedAny)
            {
                x += hSpacing;
            }

            var desired = child.DesiredSize;
            double y = rowY;
            double arrangeHeight = desired.Height;

            if (child is FrameworkElement fe)
            {
                switch (fe.VerticalAlignment)
                {
                    case VerticalAlignment.Bottom:
                        y = rowY + Math.Max(0, rowHeight - desired.Height);
                        break;
                    case VerticalAlignment.Center:
                        y = rowY + Math.Max(0, (rowHeight - desired.Height) / 2.0);
                        break;
                    case VerticalAlignment.Stretch:
                        arrangeHeight = rowHeight;
                        break;
                }
            }

            child.Arrange(new Rect(x, y, desired.Width, arrangeHeight));
            x += desired.Width;
            placedAny = true;
        }
    }
}
