using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;
using LiveChartsCore;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;

namespace maas.Controls;

// eve's one bar chart, drawn by LiveCharts2 on white: a whole as one bar of its parts, biggest first, each in ChartPalette's next colour, its
// amount written on it in white where the part is wide enough to hold it, and each part named in the one-line legend under the bar.
public sealed class BarChart : UserControl
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<ChartPart>), typeof(BarChart),
        new PropertyMetadata(null, (chart, _) => ((BarChart)chart).Draw()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(BarChart),
        new PropertyMetadata(string.Empty, (chart, _) => ((BarChart)chart).Draw()));

    public IReadOnlyList<ChartPart>? Parts { get => (IReadOnlyList<ChartPart>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    private const double ChartHeight = 30;

    // A part narrower than this share of the whole has no room for its number, which its hover and the legend still give.
    private const double LabelledShare = 0.04;

    // A UserControl draws no Background of its own, so the white is a Border round the chart.
    private readonly Border _frame = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 4) };

    public BarChart() => Content = _frame;

    private void Draw()
    {
        var panel = new StackPanel { Spacing = 2 };
        if (Title.Length > 0)
            panel.Children.Add(new TextBlock { Text = Title, FontSize = StyleSizes.Hint, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) });
        var steps = (Parts ?? []).Where(part => part.Value > 0).OrderByDescending(part => part.Value).ToArray();
        double whole = steps.Sum(part => part.Value);
        if (steps.Length > 0)
            panel.Children.Add(new CartesianChart
            {
                Height = ChartHeight,
                Series = steps.Select((part, index) => (ISeries)new StackedRowSeries<double>
                {
                    Values = [part.Value],
                    Name = part.Label,
                    Fill = new SolidColorPaint(ChartPalette.Sk(index)),
                    Stroke = null,
                    MaxBarWidth = 16,
                    DataLabelsPaint = part.Value / whole >= LabelledShare ? new SolidColorPaint(SKColors.White) : null,
                    DataLabelsSize = StyleSizes.ChartLegend,
                    DataLabelsPosition = DataLabelsPosition.Middle,
                    DataLabelsFormatter = _ => part.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture),
                }).ToArray(),
                XAxes = [new Axis { IsVisible = false, MinLimit = 0 }],
                YAxes = [new Axis { IsVisible = false }],
                LegendPosition = LegendPosition.Hidden,
                TooltipPosition = TooltipPosition.Top,
                AnimationsSpeed = TimeSpan.Zero,
            });
        if (steps.Length > 0)
            panel.Children.Add(ChartPalette.Legend(steps.Select((part, index) => (part.Label, index))));
        _frame.Child = panel;
    }
}
