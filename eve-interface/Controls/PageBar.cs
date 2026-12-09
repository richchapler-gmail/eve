using System;
using System.Collections.Generic;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace maas.Controls;

// The one bar over every page: what acts at the left, and each FilterField and anything marked AtRight, what narrows the page, at the right.
// The arithmetic is in maas.Data.PageBarLayout.
public sealed partial class PageBar : Panel
{
    private const double Spacing = 8;
    private const double GroupGap = 24;

    public static readonly DependencyProperty AtRightProperty =
        DependencyProperty.RegisterAttached("AtRight", typeof(bool), typeof(PageBar), new PropertyMetadata(false, OnAtRightChanged));

    public static bool GetAtRight(UIElement element) => (bool)element.GetValue(AtRightProperty);

    public static void SetAtRight(UIElement element, bool value) => element.SetValue(AtRightProperty, value);

    private static void OnAtRightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement { Parent: PageBar bar })
            bar.InvalidateArrange();
    }

    public PageBar() => VerticalAlignment = VerticalAlignment.Center;

    private static bool IsAtRight(UIElement child) => child is FilterField || GetAtRight(child);

    private List<(double Width, bool AtRight)> Widths()
    {
        var widths = new List<(double, bool)>(Children.Count);
        foreach (var child in Children)
            widths.Add((child.Visibility == Visibility.Visible ? child.DesiredSize.Width : 0, IsAtRight(child)));
        return widths;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        double width = PageBarLayout.Arrange(Widths(), availableSize.Width, Spacing, GroupGap).Width;
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = PageBarLayout.Arrange(Widths(), finalSize.Width, Spacing, GroupGap);
        for (int index = 0; index < Children.Count; index++)
        {
            var child = Children[index];
            double top = Math.Max(0, (finalSize.Height - child.DesiredSize.Height) / 2);
            // Rounded up, so layout rounding never hands a child a fraction less than it measured and makes it wrap or trim.
            child.Arrange(new Rect(arranged.X[index], top, Math.Ceiling(child.DesiredSize.Width), child.DesiredSize.Height));
        }
        return finalSize;
    }
}
