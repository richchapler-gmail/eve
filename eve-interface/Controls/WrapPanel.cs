using System;
using System.Collections.Generic;
using eve.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace eve.Controls;

// Hand-written because WinUI 3 has no WrapPanel and ItemsWrapGrid's uniform cells waste a line of short pills.
// The arithmetic is in eve.Data.WrapLayout so a test can call it; this is only the measure-and-arrange shell.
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

    // Above zero, every item the same width, at least that many across and more where most items are short, each cut to fit, as a turn's chunks
    // are drawn.
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(WrapPanel), new PropertyMetadata(0, OnGapChanged));

    private int _columns;

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private static void OnGapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((WrapPanel)d).InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Columns > 0 && !double.IsInfinity(availableSize.Width))
        {
            var natural = new List<double>(Children.Count);
            foreach (var child in Children)
            {
                child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                natural.Add(child.DesiredSize.Width);
            }
            _columns = WrapLayout.ColumnsFor(natural, availableSize.Width, ColumnGap, Columns);
            double width = WrapLayout.ColumnWidth(availableSize.Width, _columns, ColumnGap);
            var heights = new List<double>(Children.Count);
            foreach (var child in Children)
            {
                child.Measure(new Size(width, availableSize.Height));
                heights.Add(child.DesiredSize.Height);
            }
            return new Size(availableSize.Width, WrapLayout.InColumns(heights, availableSize.Width, _columns, ColumnGap, RowGap).Height);
        }
        // Each child is measured with unbounded width so it reports the width it wants rather than
        // the width that is left, which is what lets a pill keep its whole phrase on one line.
        var measured = new List<(double Width, double Height)>(Children.Count);

        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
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
        if (Columns > 0)
        {
            var heights = new List<double>(Children.Count);
            foreach (var child in Children)
                heights.Add(child.DesiredSize.Height);
            var columns = WrapLayout.InColumns(heights, finalSize.Width, Math.Max(_columns, Columns), ColumnGap, RowGap);
            foreach (var placed in columns.Items)
                Children[placed.Index].Arrange(new Rect(placed.X, placed.Y, placed.Width, placed.Height));
            return new Size(finalSize.Width, columns.Height);
        }
        var measured = new List<(double Width, double Height)>(Children.Count);

        foreach (var child in Children)
            measured.Add((child.DesiredSize.Width, child.DesiredSize.Height));

        var wrapped = WrapLayout.Arrange(measured, finalSize.Width, ColumnGap, RowGap);

        foreach (var placed in wrapped.Items)
            Children[placed.Index].Arrange(new Rect(placed.X, placed.Y, placed.Width, placed.Height));

        return new Size(finalSize.Width, Math.Max(wrapped.Height, 0));
    }
}
