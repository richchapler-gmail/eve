using System;
using System.Collections.Generic;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// A line of figures, "Cost: ~$0.251 | Ephemeral: 4.4 | Persistent: 6.0", drawn one way everywhere, each value right-aligned in a column as wide as
// its kind needs, so the same figures line up down every run; each caption is its value's tooltip.
public sealed class ScoreLine : ContentControl
{
    // A cost's column is wide enough for "~$0.251" and a score's for "10.0", so the same figure ends at the same place on every line and a score
    // sits by its name. Wider text such as "pending" widens its column.
    public const double CostWidthPerPoint = 4.6;
    public const double ScoreWidthPerPoint = 2.4;

    public ScoreLine(IReadOnlyList<ScoreFigure> figures, double size, Color valueColor, Color captionColor, bool captionsAsTooltips = false)
    {
        ArgumentNullException.ThrowIfNull(figures);
        IsTabStop = false;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = captionsAsTooltips ? Inline(figures, size, valueColor, captionColor) : Table(figures, size, valueColor, captionColor);
    }

    // The small line under a figure or a heading, the same size for both.
    public static double CaptionSize(double size) => Math.Max(10, Math.Round(size * 0.6));

    private static StackPanel Inline(IReadOnlyList<ScoreFigure> figures, double size, Color valueColor, Color captionColor)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        for (int index = 0; index < figures.Count; index++)
        {
            if (index > 0)
                line.Children.Add(Text("|", size, valueColor, bold: false));
            var value = Text(figures[index].Text, size, figures[index].IsPending ? captionColor : valueColor, bold: true);
            if (figures[index].Caption.Length > 0)
                ToolTipService.SetToolTip(value, figures[index].Caption);
            line.Children.Add(value);
        }
        return line;
    }

    private static Grid Table(IReadOnlyList<ScoreFigure> figures, double size, Color valueColor, Color captionColor)
    {
        var table = new Grid { VerticalAlignment = VerticalAlignment.Center };
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int index = 0; index < figures.Count; index++)
        {
            var figure = figures[index];
            var ink = figure.IsPending ? captionColor : valueColor;
            if (index > 0)
            {
                var bar = Text("|", size, valueColor, bold: false);
                bar.Margin = new Thickness(Math.Round(size * 0.7), 0, Math.Round(size * 0.7), 0);
                Place(table, bar, 0, Column(table, GridLength.Auto));
            }

            Place(table, Text(figure.Name + ":", size, ink, bold: true), 0, Column(table, GridLength.Auto));

            int valueColumn = Column(table, GridLength.Auto);
            table.ColumnDefinitions[valueColumn].MinWidth = Math.Round(size * (figure.Name == ScoreFigure.CostName ? CostWidthPerPoint : ScoreWidthPerPoint));
            var value = Text(figure.Value, size, ink, bold: true);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            // A gap after the name even when the value is wider than its column, as "pending" is.
            value.Margin = new Thickness(Math.Round(size * 0.35), 0, 0, 0);
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            // No caption under the value, its words in the tooltip instead.
            ToolTipService.SetToolTip(value, figure.Caption.Length > 0 ? $"{figure.Value}, {figure.Caption}" : figure.Value);
            Place(table, value, 0, valueColumn);
        }
        return table;
    }

    private static int Column(Grid table, GridLength width)
    {
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return table.ColumnDefinitions.Count - 1;
    }

    private static void Place(Grid table, FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        table.Children.Add(element);
    }

    private static TextBlock Text(string text, double size, Color color, bool bold) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = new SolidColorBrush(color),
        TextWrapping = TextWrapping.NoWrap,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Top
    };
}
