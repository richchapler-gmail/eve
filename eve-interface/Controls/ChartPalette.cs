using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;

namespace maas.Controls;

// The charts' one set of colours, ChartHues: ten muted hues far enough apart to tell neighbours apart on white, given biggest part first, so the colour
// says nothing the order does not; and the one legend, a swatch and its words per part, on one framed line under the chart.
public static class ChartPalette
{
    public static SKColor Sk(int index) => new(Red(index), Green(index), Blue(index));

    public static Windows.UI.Color Color(int index) => Microsoft.UI.ColorHelper.FromArgb(0xFF, Red(index), Green(index), Blue(index));

    private static uint Hue(int index) => maas.Data.ChartHues.Hue(index);
    private static byte Red(int index) => (byte)(Hue(index) >> 16);
    private static byte Green(int index) => (byte)(Hue(index) >> 8);
    private static byte Blue(int index) => (byte)Hue(index);

    // Each part's words beside its swatch, in the order given, on ONE line in a thin frame centred under the chart, in the legend size and never
    // bold; a line wider than its chart shrinks to fit rather than wrapping, so the legend stays a key and never a second block of text.
    public static FrameworkElement Legend(IEnumerable<(string Label, int ColorIndex)> parts)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var (label, colorIndex) in parts)
            line.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                Children =
                {
                    new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color(colorIndex)), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, FontSize = StyleSizes.ChartLegend, FontWeight = Microsoft.UI.Text.FontWeights.Normal, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black), VerticalAlignment = VerticalAlignment.Center },
                },
            });
        var frame = new Border { Child = line, BorderBrush = StyleBrushes.Named("BarBorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2) };
        return new Viewbox { Child = frame, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center };
    }
}
