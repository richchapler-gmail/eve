using System;
using System.Linq;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace maas.Controls;

// Equal columns of cards, filled left to right a row at a time; the arithmetic is maas.Data.ColumnLayout.
public sealed partial class ColumnPanel : Panel
{
    public static readonly DependencyProperty ColumnGapProperty =
        DependencyProperty.Register(nameof(ColumnGap), typeof(double), typeof(ColumnPanel), new PropertyMetadata(8.0, OnLayoutChanged));

    public static readonly DependencyProperty RowGapProperty =
        DependencyProperty.Register(nameof(RowGap), typeof(double), typeof(ColumnPanel), new PropertyMetadata(0.0, OnLayoutChanged));

    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(ColumnPanel), new PropertyMetadata(2, OnLayoutChanged));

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

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((ColumnPanel)d).InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize)
    {
        double available = double.IsInfinity(availableSize.Width) ? 1200 : availableSize.Width;
        double column = ColumnLayout.ColumnWidth(available, ColumnGap, Columns);

        foreach (var child in Children)
            child.Measure(new Size(column, double.PositiveInfinity));

        var arranged = ColumnLayout.Arrange(Children.Select(child => child.DesiredSize.Height).ToArray(), available, ColumnGap, Columns, RowGap);
        return new Size(available, arranged.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = ColumnLayout.Arrange(Children.Select(child => child.DesiredSize.Height).ToArray(), finalSize.Width, ColumnGap, Columns, RowGap);

        foreach (var placed in arranged.Items)
            Children[placed.Index].Arrange(new Rect(placed.X, placed.Y, placed.Width, placed.Height));

        return new Size(finalSize.Width, arranged.Height);
    }
}
