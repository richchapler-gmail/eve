using System;
using System.Collections.Generic;
using System.Linq;
using eve.Data;
using LiveChartsCore;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;

namespace eve.Controls;

// eve's one bar chart, drawn by LiveCharts2 on white: a whole as one bar of its parts, biggest first, in shades of one blue from dark to light,
// each part named with its amount on one line under the bar; the order says what took longest, and a part too thin to see names itself on hover.
public sealed class BarChart : UserControl
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<ChartPart>), typeof(BarChart),
        new PropertyMetadata(null, (chart, _) => ((BarChart)chart).Draw()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(BarChart),
        new PropertyMetadata(string.Empty, (chart, _) => ((BarChart)chart).Draw()));

    public IReadOnlyList<ChartPart>? Parts { get => (IReadOnlyList<ChartPart>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    private const double ChartHeight = 64;

    // A UserControl draws no Background of its own, so the white is a Border round the chart.
    private readonly Border _frame = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 4) };

    public BarChart() => Content = _frame;

    private void Draw()
    {
        var panel = new StackPanel { Spacing = 2 };
        if (Title.Length > 0)
            panel.Children.Add(new TextBlock { Text = Title, FontSize = StyleSizes.Hint, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) });
        var steps = (Parts ?? []).Where(part => part.Value > 0).OrderByDescending(part => part.Value).ToArray();
        if (steps.Length > 0)
            panel.Children.Add(new CartesianChart
            {
                Height = ChartHeight,
                Series = steps.Select((part, index) => (ISeries)new StackedRowSeries<double>
                {
                    Values = [part.Value],
                    Name = part.Label,
                    Fill = new SolidColorPaint(Shade(index, steps.Length)),
                    Stroke = null,
                    MaxBarWidth = 16,
                }).ToArray(),
                XAxes = [new Axis { IsVisible = false, MinLimit = 0 }],
                YAxes = [new Axis { IsVisible = false }],
                LegendPosition = LegendPosition.Bottom,
                LegendTextPaint = new SolidColorPaint(SKColors.Black),
                LegendTextSize = StyleSizes.Hint,
                TooltipPosition = TooltipPosition.Top,
                AnimationsSpeed = TimeSpan.Zero,
            });
        _frame.Child = panel;
    }

    // The longest part darkest, the shortest lightest, in even steps of one blue between them.
    private static SKColor Shade(int index, int count)
    {
        double at = count <= 1 ? 0 : (double)index / (count - 1);
        byte Mix(byte dark, byte light) => (byte)Math.Round(dark + (light - dark) * at);
        return new SKColor(Mix(0x1D, 0xBF), Mix(0x6F, 0xDB), Mix(0xD8, 0xFE));
    }
}
