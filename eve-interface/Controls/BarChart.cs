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
// amount written on it in white where the part is wide enough to hold it, each part named in the one-line legend under the bar, and the
// part under the pointer named with its amount in a tooltip.
public sealed class BarChart : UserControl
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<ChartPart>), typeof(BarChart),
        new PropertyMetadata(null, (chart, _) => ((BarChart)chart).Draw()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(BarChart),
        new PropertyMetadata(string.Empty, (chart, _) => ((BarChart)chart).Draw()));

    public IReadOnlyList<ChartPart>? Parts { get => (IReadOnlyList<ChartPart>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    private const double ChartHeight = 30;

    // A part narrower than this share of the whole has no room for its number, which its hover still gives.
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
            panel.Children.Add(Chart(steps, whole));
        if (steps.Length > 0)
            panel.Children.Add(ChartPalette.Legend(steps.Select((part, index) => (part.Label, index))));
        _frame.Child = panel;
    }

    private static CartesianChart Chart(ChartPart[] steps, double whole)
    {
        var chart = new CartesianChart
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
                    DataLabelsSize = StyleSizes.ChartDataLabel,
                    DataLabelsPosition = DataLabelsPosition.Middle,
                    DataLabelsFormatter = _ => part.Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture),
                }).ToArray(),
                // The bar fills the chart edge to edge, so where the pointer is across it says which part it is over.
                XAxes = [new Axis { IsVisible = false, MinLimit = 0, MaxLimit = whole }],
                YAxes = [new Axis { IsVisible = false }],
                DrawMargin = new Margin(0, 0, 0, 0),
                LegendPosition = LegendPosition.Hidden,
                // LiveCharts draws its tooltip inside the chart, which a bar this short clips; a WinUI tooltip floats free of it.
                TooltipPosition = TooltipPosition.Hidden,
                AnimationsSpeed = TimeSpan.Zero,
            };
        var tip = new ToolTip();
        ToolTipService.SetToolTip(chart, tip);
        chart.PointerMoved += (_, args) =>
        {
            int index = chart.ActualWidth > 0 ? ChartPart.At(steps, args.GetCurrentPoint(chart).Position.X / chart.ActualWidth) : -1;
            tip.Content = index < 0 ? null : $"{steps[index].Label} {steps[index].Value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)}";
        };
        return chart;
    }
}
