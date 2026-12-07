using System;
using System.Collections.Generic;
using System.Linq;
using eve.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace eve.Controls;

// eve's one bar chart: a whole as one bar of its parts, biggest first, in shades of one blue from dark to light; each label sits above the bar on
// a line down to its piece, raised a row when it would run into the one before, so no label is lost in another. A turn's time, a lexicon's words
// and a gazetteer's places all draw through it.
public sealed class BarChart : StackPanel
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<ChartPart>), typeof(BarChart),
        new PropertyMetadata(null, (chart, _) => ((BarChart)chart).Draw()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(BarChart),
        new PropertyMetadata(string.Empty, (chart, _) => ((StepsChart)chart).Draw()));

    public IReadOnlyList<ChartPart>? Parts { get => (IReadOnlyList<ChartPart>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    // The labels' colour, white over eve's dark boxes, the box text's colour over a light one.
    public Brush LabelBrush { get; set; } = new SolidColorBrush(Microsoft.UI.Colors.White);

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    private const double BarHeight = 14;
    private const double RowHeight = 15;
    private const double Gap = 8;

    public BarChart() => Spacing = 2;

    private void Draw()
    {
        Children.Clear();
        if (Title.Length > 0)
            Children.Add(new TextBlock { Text = Title, FontSize = StyleSizes.Hint, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = LabelBrush });
        var steps = (Parts ?? []).Where(part => part.Value > 0).OrderByDescending(part => part.Value).ToArray();
        if (steps.Length == 0)
            return;

        var labels = new Canvas();
        var bar = new Grid { Height = BarHeight };
        for (int index = 0; index < steps.Length; index++)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(steps[index].Value, GridUnitType.Star) });
            var piece = new Border { Background = new SolidColorBrush(Shade(index, steps.Length)) };
            ToolTipService.SetToolTip(piece, steps[index].Label);
            Grid.SetColumn(piece, index);
            bar.Children.Add(piece);
        }
        bar.SizeChanged += (_, _) => Place(labels, bar, steps, LabelBrush);
        Children.Add(labels);
        Children.Add(bar);
    }

    // Each label centred over its piece where it fits, else raised a row, with a line from its foot down to the piece's middle.
    private static void Place(Canvas labels, Grid bar, IReadOnlyList<ChartPart> steps, Brush brush)
    {
        labels.Children.Clear();
        double width = bar.ActualWidth;
        var rowEnds = new List<double>();
        var placed = new List<(TextBlock Text, double Left, int Row, double Middle)>();
        double start = 0;
        for (int index = 0; index < steps.Count && index < bar.ColumnDefinitions.Count; index++)
        {
            double piece = bar.ColumnDefinitions[index].ActualWidth;
            double middle = start + piece / 2;
            start += piece;
            var text = new TextBlock { Text = steps[index].Label, FontSize = StyleSizes.Hint, Foreground = brush, TextWrapping = TextWrapping.NoWrap };
            text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Clamp(middle - text.DesiredSize.Width / 2, 0, Math.Max(0, width - text.DesiredSize.Width));
            int row = rowEnds.FindIndex(end => left >= end + Gap);
            if (row < 0)
            {
                row = rowEnds.Count;
                rowEnds.Add(0);
            }
            rowEnds[row] = left + text.DesiredSize.Width;
            placed.Add((text, left, row, middle));
        }
        labels.Height = rowEnds.Count * RowHeight;
        foreach (var (text, left, row, middle) in placed)
        {
            double top = (rowEnds.Count - 1 - row) * RowHeight;
            Canvas.SetLeft(text, left);
            Canvas.SetTop(text, top);
            labels.Children.Add(text);
            labels.Children.Add(new Line
            {
                X1 = middle, X2 = middle, Y1 = top + RowHeight - 1, Y2 = labels.Height,
                Stroke = brush, StrokeThickness = 1, Opacity = 0.7,
            });
        }
    }

    // The longest step darkest, the shortest lightest, in even steps of one blue between them.
    private static Windows.UI.Color Shade(int index, int count)
    {
        double at = count <= 1 ? 0 : (double)index / (count - 1);
        byte Mix(byte dark, byte light) => (byte)Math.Round(dark + (light - dark) * at);
        return Microsoft.UI.ColorHelper.FromArgb(0xFF, Mix(0x1D, 0xBF), Mix(0x6F, 0xDB), Mix(0xD8, 0xFE));
    }
}
