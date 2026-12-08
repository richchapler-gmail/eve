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

// A turn's time on one clock, drawn by LiveCharts2 on white: Real time above Async, each step where it ran against a shared axis of clock
// times, so what ran after the answer reads against what the answer waited on. Colours go biggest step first, as every chart's do.
public sealed class TimelineChart : UserControl
{
    public static readonly DependencyProperty TimelineProperty = DependencyProperty.Register(nameof(Timeline), typeof(TurnTimeline), typeof(TimelineChart),
        new PropertyMetadata(null, (chart, _) => ((TimelineChart)chart).Draw()));

    public TurnTimeline? Timeline { get => (TurnTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }

    private const double RowHeight = 30;

    // A UserControl draws no Background of its own, so the white is a Border round the chart.
    private readonly Border _frame = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 4) };

    public TimelineChart() => Content = _frame;

    private void Draw()
    {
        if (Timeline is not { } timeline || timeline.Rows.All(row => row.Steps.Count == 0))
        {
            _frame.Child = new TextBlock
            {
                Text = string.Join(" | ", (Timeline?.Rows ?? []).Select(row => row.Title)),
                FontSize = StyleSizes.Hint,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
            };
            return;
        }

        // The bottom row is the axis' first, so the rows are laid in reverse to read Real time above Async.
        var rows = timeline.Rows.Reverse().ToArray();
        var colours = timeline.Rows.SelectMany(row => row.Steps).OrderByDescending(step => step.Ms)
            .Select((step, index) => (step, index)).ToDictionary(pair => pair.step, pair => pair.index, ReferenceEqualityComparer.Instance);
        var series = new List<ISeries>();
        for (int row = 0; row < rows.Length; row++)
        {
            long at = 0;
            foreach (var step in rows[row].Steps)
            {
                // The wait before a step is a piece no one sees, so the next stands where it ran.
                if (step.StartMs > at)
                    series.Add(Piece(rows.Length, row, step.StartMs - at, null, string.Empty));
                series.Add(Piece(rows.Length, row, step.Ms, ChartPalette.Sk(colours[step]), $"{step.Name} {TurnTimingAnalysis.Seconds(step.Ms)}"));
                at = Math.Max(at, step.StartMs) + step.Ms;
            }
        }

        DateTimeOffset start = timeline.Start;
        var chart = new CartesianChart
        {
            Height = RowHeight * rows.Length + 28,
            Series = series,
            XAxes =
            [
                new Axis
                {
                    MinLimit = 0,
                    Labeler = ms => DisplayClock.Format(start.AddMilliseconds(ms), "h:mm:ss"),
                    LabelsPaint = new SolidColorPaint(SKColors.DimGray),
                    TextSize = StyleSizes.Hint,
                    SeparatorsPaint = new SolidColorPaint(new SKColor(0xE5, 0xE7, 0xEB)),
                },
            ],
            YAxes =
            [
                new Axis
                {
                    Labels = rows.Select(row => row.Title).ToArray(),
                    LabelsPaint = new SolidColorPaint(SKColors.Black),
                    TextSize = StyleSizes.Hint,
                    // The lightest rule between the rows, so each row's steps read as its own lane.
                    SeparatorsPaint = new SolidColorPaint(new SKColor(0xE5, 0xE7, 0xEB)) { StrokeThickness = 1 },
                    SeparatorsAtCenter = false,
                },
            ],
            LegendPosition = LegendPosition.Hidden,
            TooltipPosition = TooltipPosition.Top,
            AnimationsSpeed = TimeSpan.Zero,
        };
        var legend = ChartPalette.Legend(timeline.Rows.SelectMany(row => row.Steps).OrderByDescending(step => step.Ms)
            .Select(step => ($"{step.Name} {TurnTimingAnalysis.Seconds(step.Ms)}", colours[step])));
        _frame.Child = new StackPanel { Spacing = 2, Children = { chart, legend } };
    }

    // One piece of one row: its length on that row and nothing on the other, so every row stacks only its own pieces; a wait is unfilled and unnamed.
    private static ISeries Piece(int rowCount, int row, long ms, SKColor? colour, string name)
    {
        var values = new double[rowCount];
        values[row] = ms;
        return new StackedRowSeries<double>
        {
            Values = values,
            Name = name,
            Fill = colour is { } fill ? new SolidColorPaint(fill) : null,
            Stroke = null,
            MaxBarWidth = 14,
            IsHoverable = colour is not null,
            IsVisibleAtLegend = false,
        };
    }
}
