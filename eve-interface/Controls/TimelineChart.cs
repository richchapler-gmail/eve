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

// A turn's time, drawn by LiveCharts2 on white: Real-Time above Async with the clock between them, each step where it ran, each
// stretch at its own scale with the time between them cut out. Colours go biggest step first, as every chart's do.
public sealed class TimelineChart : UserControl
{
    public static readonly DependencyProperty TimelineProperty = DependencyProperty.Register(nameof(Timeline), typeof(TurnTimeline), typeof(TimelineChart),
        new PropertyMetadata(null, (chart, _) => ((TimelineChart)chart).Draw()));

    public TurnTimeline? Timeline { get => (TurnTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }

    // Tight, so the chart takes no more of the turn's box than its lanes need.
    private const double RowHeight = 16;
    private const double AxisHeight = 13;
    private const double BreakWidth = 52;
    private const float RightMargin = 6;
    private static readonly SKColor RuleColour = new(0xE5, 0xE7, 0xEB);

    // A UserControl draws no Background of its own, so the white is a Border round the chart.
    private const double FramePadding = 6;
    private readonly Border _frame = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, FramePadding, 8, FramePadding) };

    public TimelineChart() => Content = _frame;

    // Each stretch of the clock as a chart at its own scale, a comic's double slash and the time cut out between them, and under each chart, on one
    // line, the legend of the steps it draws in the order they ran; the lanes' names are TimelineLaneNames', beside the box as every label is.
    private void Draw()
    {
        if (Timeline is not { } timeline || timeline.Rows.All(row => row.Steps.Count == 0))
        {
            _frame.Child = new TextBlock
            {
                Text = "nothing timed",
                FontSize = StyleSizes.ChartLabel,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.DimGray),
            };
            return;
        }

        // Keyed by the step itself, since two steps can carry the same name and time.
        var colours = new Dictionary<TimelineStep, int>(ReferenceEqualityComparer.Instance);
        foreach (var (step, index) in timeline.Rows.SelectMany(row => row.Steps).OrderByDescending(step => step.Ms).Select((step, index) => (step, index)))
            colours[step] = index;
        var stretches = timeline.Stretches();
        var grid = new Grid { ColumnSpacing = 0, RowSpacing = 0 };
        for (int index = 0; index < stretches.Count; index++)
        {
            if (index > 0)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BreakWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int index = 0; index < stretches.Count; index++)
        {
            int column = index * 2;
            var stretch = stretches[index];
            if (index > 0)
            {
                var slash = DoubleSlash(TurnTimingAnalysis.Short(stretch.FromMs - stretches[index - 1].ToMs));
                Grid.SetColumn(slash, column - 1);
                grid.Children.Add(slash);
            }
            var chart = Stretch(timeline, stretch, colours);
            Grid.SetColumn(chart, column);
            grid.Children.Add(chart);

            var legend = ChartPalette.Legend(timeline.Rows.SelectMany(row => row.Steps)
                .Where(step => step.StartMs >= stretch.FromMs && step.StartMs < stretch.ToMs).OrderBy(step => step.StartMs)
                .Select(step => ($"{step.Name} {TurnTimingAnalysis.Seconds(step.Ms)}", colours[step])), StyleSizes.ChartLabel);
            Grid.SetRow(legend, 1);
            Grid.SetColumn(legend, column);
            grid.Children.Add(legend);
        }
        _frame.Child = grid;
    }

    // Where the first lane starts inside the white box, how tall each is and the clock's strip after the first, so TimelineLaneNames sets each
    // name level with its lane.
    public const double LanesTop = FramePadding;
    public const double LaneHeight = RowHeight;
    public const double TickStripHeight = AxisHeight;

    // A comic's double slash across the lanes, and under it how much of the clock was cut out.
    private static FrameworkElement DoubleSlash(string cut)
    {
        double height = RowHeight * 2 + AxisHeight;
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

    // One stretch of the clock: each lane its own chart on the same scale, Real-Time above Async, a wait before a step unfilled, and the clock's
    // minutes and seconds across the middle between the first lane and the rest, where both read them.
    private static FrameworkElement Stretch(TurnTimeline timeline, TimelineStretch stretch, IReadOnlyDictionary<TimelineStep, int> colours)
    {
        long length = Math.Max(1, stretch.ToMs - stretch.FromMs);
        DateTimeOffset start = timeline.Start.AddMilliseconds(stretch.FromMs);
        var ticks = TurnTimingAnalysis.TickOffsets(start, length);
        var panel = new StackPanel();
        for (int row = 0; row < timeline.Rows.Count; row++)
        {
            if (row == 1)
                panel.Children.Add(TickStrip(start, length, ticks));
            panel.Children.Add(Lane(timeline.Rows[row], stretch, length, ticks, colours));
        }
        return panel;
    }

    private static CartesianChart Lane(TimelineRow lane, TimelineStretch stretch, long length, IReadOnlyList<double> ticks, IReadOnlyDictionary<TimelineStep, int> colours)
    {
        var series = new List<ISeries>();
        long at = 0;
        foreach (var step in lane.Steps.Where(step => step.StartMs >= stretch.FromMs && step.StartMs < stretch.ToMs))
        {
            long startsAt = step.StartMs - stretch.FromMs;
            if (startsAt > at)
                series.Add(Piece(startsAt - at, null, string.Empty));
            series.Add(Piece(step.Ms, ChartPalette.Sk(colours[step]), $"{step.Name} {TurnTimingAnalysis.Seconds(step.Ms)}"));
            at = Math.Max(at, startsAt) + step.Ms;
        }

        return new CartesianChart
        {
            Height = RowHeight,
            Series = series,
            DrawMargin = new Margin(0, 0, RightMargin, 0),
            XAxes =
            [
                new Axis
                {
                    MinLimit = 0,
                    MaxLimit = length,
                    LabelsPaint = null,
                    CustomSeparators = ticks,
                    SeparatorsPaint = new SolidColorPaint(RuleColour),
                },
            ],
            YAxes = [new Axis { Labels = [string.Empty], LabelsPaint = null, SeparatorsPaint = null }],
            LegendPosition = LegendPosition.Hidden,
            TooltipPosition = TooltipPosition.Top,
            AnimationsSpeed = TimeSpan.Zero,
        };
    }

    // The ticks' clock times laid where the lanes' rules fall, each centred on its rule and kept inside the strip.
    private static FrameworkElement TickStrip(DateTimeOffset start, long length, IReadOnlyList<double> ticks)
    {
        var strip = new Grid { Height = AxisHeight };
        var labels = ticks.Select(ms => new TextBlock
        {
            Text = Tick(start, ms),
            FontSize = StyleSizes.ChartLabel - 1,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.DimGray),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        }).ToArray();
        foreach (var label in labels)
            strip.Children.Add(label);
        strip.SizeChanged += (_, args) =>
        {
            double width = Math.Max(0, args.NewSize.Width - RightMargin);
            for (int index = 0; index < labels.Length; index++)
            {
                labels[index].Measure(new Windows.Foundation.Size(double.PositiveInfinity, AxisHeight));
                double half = labels[index].DesiredSize.Width / 2;
                double x = Math.Clamp(width * ticks[index] / length - half, 0, Math.Max(0, args.NewSize.Width - half * 2));
                labels[index].Margin = new Thickness(x, 0, 0, 0);
            }
        };
        return strip;
    }

    // A tick as minutes and seconds of the clock, 51:29.
    private static string Tick(DateTimeOffset start, double ms)
        => DisplayClock.InZone(start.AddMilliseconds(ms)).ToString("mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    // One piece of a lane, a wait unfilled and unnamed.
    private static ISeries Piece(long ms, SKColor? colour, string name)
        => new StackedRowSeries<double>
        {
            Values = [ms],
            Name = name,
            Fill = colour is { } fill ? new SolidColorPaint(fill) : null,
            Stroke = null,
            MaxBarWidth = 14,
            IsHoverable = colour is not null,
            IsVisibleAtLegend = false,
        };
}
