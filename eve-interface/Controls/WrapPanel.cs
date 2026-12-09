using System;
using System.Collections.Generic;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace maas.Controls;

// Hand-written because WinUI 3 has no WrapPanel and ItemsWrapGrid's uniform cells waste a line of short pills.
// The arithmetic is in maas.Data.WrapLayout so a test can call it; this is only the measure-and-arrange shell.
public sealed partial class WrapPanel : Panel
{
    public static readonly DependencyProperty ColumnGapProperty =
        DependencyProperty.Register(nameof(ColumnGap), typeof(double), typeof(WrapPanel), new PropertyMetadata(6.0, OnGapChanged));

    public static readonly DependencyProperty RowGapProperty =
        DependencyProperty.Register(nameof(RowGap), typeof(double), typeof(WrapPanel), new PropertyMetadata(6.0, OnGapChanged));

    public double ColumnGap
    {
        get => (double)GetValue(ColumnGapProperty);
        set => SetValue(ColumnGapProperty, value);
    }

    public double RowGap
    {
        get => (double)GetValue(RowGapProperty);
        set => SetValue(RowGapProperty, value);
    }

    // Above zero, the most of the line one item may take, as a share of it: each item as wide as its text up to that, cut past it, and as many to
    // a line as fit, as a turn's chunks are drawn at half.
    public static readonly DependencyProperty MaxItemShareProperty =
        DependencyProperty.Register(nameof(MaxItemShare), typeof(double), typeof(WrapPanel), new PropertyMetadata(0.0, OnGapChanged));

    public double MaxItemShare
    {
        get => (double)GetValue(MaxItemShareProperty);
        set => SetValue(MaxItemShareProperty, value);
    }

    private static void OnGapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WrapPanel)d).InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize)
    {
        // Each child is measured with unbounded width so it reports the width it wants rather than
        // the width that is left, which is what lets a pill keep its whole phrase on one line.
        var measured = new List<(double Width, double Height)>(Children.Count);

        foreach (var child in Children)
        {
            double widest = MaxItemShare > 0 && !double.IsInfinity(availableSize.Width)
                ? Math.Max(0, availableSize.Width * MaxItemShare - ColumnGap / 2) : double.PositiveInfinity;
            child.Measure(new Size(widest, availableSize.Height));
            measured.Add((child.DesiredSize.Width, child.DesiredSize.Height));
        }

        double available = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        var wrapped = WrapLayout.Arrange(measured, available, ColumnGap, RowGap);

        return new Size(
            double.IsInfinity(availableSize.Width) ? wrapped.Width : Math.Min(wrapped.Width, availableSize.Width),
            wrapped.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var measured = new List<(double Width, double Height)>(Children.Count);

        foreach (var child in Children)
            measured.Add((child.DesiredSize.Width, child.DesiredSize.Height));

        var wrapped = WrapLayout.Arrange(measured, finalSize.Width, ColumnGap, RowGap);

        foreach (var placed in wrapped.Items)
            Children[placed.Index].Arrange(new Rect(placed.X, placed.Y, placed.Width, placed.Height));

        return new Size(finalSize.Width, Math.Max(wrapped.Height, 0));
    }
}
