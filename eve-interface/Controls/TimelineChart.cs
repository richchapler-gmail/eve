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

// A turn's time, drawn by LiveCharts2 on white: Real-Time above Async, each step where it ran on the clock, each lane's stretch
// at its own scale with the time between them cut out. Colours go biggest step first, as every chart's do.
public sealed class TimelineChart : UserControl
{
    public static readonly DependencyProperty TimelineProperty = DependencyProperty.Register(nameof(Timeline), typeof(TurnTimeline), typeof(TimelineChart),
        new PropertyMetadata(null, (chart, _) => ((TimelineChart)chart).Draw()));

    public TurnTimeline? Timeline { get => (TurnTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }

    private const double RowHeight = 22;
    private const double AxisHeight = 16;
    private const double BreakWidth = 52;
    private static readonly SKColor RuleColour = new(0xE5, 0xE7, 0xEB);

    // A UserControl draws no Background of its own, so the white is a Border round the chart.
    private readonly Border _frame = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 6, 8, 6) };

    public TimelineChart() => Content = _frame;

    // The lanes' names in a column of their own, then each stretch of the clock as a chart at its own scale, a comic's double slash and the time
    // cut out between them; under them a legend line per lane, starting where the charts start.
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

        // Keyed by the step itself, since two steps can carry the same name and time.
        var colours = new Dictionary<TimelineStep, int>(ReferenceEqualityComparer.Instance);
        foreach (var (step, index) in timeline.Rows.SelectMany(row => row.Steps).OrderByDescending(step => step.Ms).Select((step, index) => (step, index)))
            colours[step] = index;
        var stretches = timeline.Stretches();
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 2 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int index = 0; index < stretches.Count; index++)
        {
            if (index > 0)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BreakWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        grid.Children.Add(LaneNames(timeline.Rows));
        for (int index = 0; index < stretches.Count; index++)
        {
            int column = 1 + index * 2;
            if (index > 0)
            {
                var slash = DoubleSlash(TurnTimingAnalysis.Short(stretches[index].FromMs - stretches[index - 1].ToMs));
                Grid.SetColumn(slash, column - 1);
                grid.Children.Add(slash);
            }
            var chart = Stretch(timeline, stretches[index], colours);
            Grid.SetColumn(chart, column);
            grid.Children.Add(chart);
        }

        // A legend line per lane with steps, in the lanes' order, its swatches starting where the charts start and in the order the steps ran, so
        // each name is found where its piece is without telling colours apart.
        int line = 1;
        foreach (var row in timeline.Rows.Where(row => row.Steps.Count > 0))
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var legend = ChartPalette.Legend(row.Steps.OrderBy(step => step.StartMs)
                .Select(step => ($"{step.Name} {TurnTimingAnalysis.Seconds(step.Ms)}", colours[step])), StyleSizes.ChartLabel);
            Grid.SetRow(legend, line);
            Grid.SetColumn(legend, 1);
            Grid.SetColumnSpan(legend, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(legend);
            line++;
        }
        _frame.Child = grid;
    }

    // The lanes' names, right-aligned against the charts, each the height of its lane, with the axis' height left under them.
    private static FrameworkElement LaneNames(IReadOnlyList<TimelineRow> rows)
    {
        var names = new StackPanel { Margin = new Thickness(0, 0, 8, AxisHeight) };
        foreach (var row in rows)
            names.Children.Add(new TextBlock
            {
                Text = row.Title,
                Height = RowHeight,
                FontSize = StyleSizes.ChartLabel,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
                HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right,
                Padding = new Thickness(0, 3, 0, 0),
            });
        return names;
    }

    // A comic's double slash across the lanes, and under it how much of the clock was cut out.
    private static FrameworkElement DoubleSlash(string cut)
    {
        double height = RowHeight * 2;
        var canvas = new Canvas { Width = BreakWidth, Height = height };
        foreach (double x in new[] { BreakWidth / 2 - 4, BreakWidth / 2 + 3 })
            canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
            {
                X1 = x + 4, Y1 = 2, X2 = x - 4, Y2 = height - 2,
                Stroke = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x9C, 0xA3, 0xAF)),
                StrokeThickness = 1.5,
            });
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                canvas,
                new TextBlock { Text = "+" + cut, FontSize = StyleSizes.ChartLabel, Foreground = new SolidColorBrush(Microsoft.UI.Colors.DimGray), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.NoWrap },
            },
        };
    }

    // One stretch of the clock as its own chart: each lane's steps inside it, a wait before a step unfilled, its axis its own clock times.
    private static CartesianChart Stretch(TurnTimeline timeline, TimelineStretch stretch, IReadOnlyDictionary<TimelineStep, int> colours)
    {
        // The bottom row is the axis' first, so the rows are laid in reverse to read Real-Time above Async.
        var rows = timeline.Rows.Reverse().ToArray();
        var series = new List<ISeries>();
        for (int row = 0; row < rows.Length; row++)
        {
            long at = 0;
            foreach (var step in rows[row].Steps.Where(step => step.StartMs >= stretch.FromMs && step.StartMs < stretch.ToMs))
            {
                long startsAt = step.StartMs - stretch.FromMs;
                if (startsAt > at)
                    series.Add(Piece(rows.Length, row, startsAt - at, null, string.Empty));
                series.Add(Piece(rows.Length, row, step.Ms, ChartPalette.Sk(colours[step]), $"{step.Name} {TurnTimingAnalysis.Seconds(step.Ms)}"));
                at = Math.Max(at, startsAt) + step.Ms;
            }
        }

        DateTimeOffset start = timeline.Start.AddMilliseconds(stretch.FromMs);
        return new CartesianChart
        {
            Height = RowHeight * rows.Length + AxisHeight,
            Series = series,
            DrawMargin = new Margin(0, 0, 6, (float)AxisHeight),
            XAxes =
            [
                new Axis
                {
                    MinLimit = 0,
                    MaxLimit = Math.Max(1, stretch.ToMs - stretch.FromMs),
                    Labeler = ms => Tick(start, stretch, ms),
                    LabelsPaint = new SolidColorPaint(SKColors.DimGray),
                    TextSize = StyleSizes.ChartLabel - 1,
                    SeparatorsPaint = new SolidColorPaint(RuleColour),
                },
            ],
            YAxes =
            [
                new Axis
                {
                    Labels = rows.Select(_ => string.Empty).ToArray(),
                    LabelsPaint = null,
                    // The lightest rule between the rows, so each row's steps read as its own lane.
                    SeparatorsPaint = new SolidColorPaint(RuleColour) { StrokeThickness = 1 },
                    SeparatorsAtCenter = false,
                },
            ],
            LegendPosition = LegendPosition.Hidden,
            TooltipPosition = TooltipPosition.Top,
            AnimationsSpeed = TimeSpan.Zero,
        };
    }

    // A tick on a stretch's axis as a plain clock, 6:53; a stretch under two minutes long has one clock at its start and seconds after it, +2 s,
    // since every tick would read the same minute.
    private static string Tick(DateTimeOffset start, TimelineStretch stretch, double ms)
    {
        if (stretch.ToMs - stretch.FromMs >= 120_000 || ms <= 0)
            return DisplayClock.InZone(start.AddMilliseconds(ms)).ToString("h:mm", System.Globalization.CultureInfo.InvariantCulture);
        return "+" + TurnTimingAnalysis.Short((long)ms).Replace(".0 s", " s");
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
