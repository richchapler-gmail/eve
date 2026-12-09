using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;

namespace maas.Controls;

// The charts' one set of colours: ten muted hues far enough apart to tell neighbours apart on white, given biggest part first, so the colour
// says nothing the order does not; and the one legend, a swatch and its words per part, wrapping on one line under the chart.
public static class ChartPalette
{
    private static readonly uint[] Hues = [0x4E79A7, 0xF28E2B, 0x59A14F, 0xE15759, 0x76B7B2, 0xEDC948, 0xB07AA1, 0xFF9DA7, 0x9C755F, 0xBAB0AC];

    public static SKColor Sk(int index) => new(Red(index), Green(index), Blue(index));

    public static Windows.UI.Color Color(int index) => Microsoft.UI.ColorHelper.FromArgb(0xFF, Red(index), Green(index), Blue(index));

    private static uint Hue(int index) => Hues[((index % Hues.Length) + Hues.Length) % Hues.Length];
    private static byte Red(int index) => (byte)(Hue(index) >> 16);
    private static byte Green(int index) => (byte)(Hue(index) >> 8);
    private static byte Blue(int index) => (byte)Hue(index);

    // Each part's words beside its swatch, in the order given, wrapping where the line runs out.
    public static FrameworkElement Legend(IEnumerable<(string Label, int ColorIndex)> parts, double? fontSize = null)
    {
        var legend = new WrapPanel { ColumnGap = 14, RowGap = 2 };
        foreach (var (label, colorIndex) in parts)
            legend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color(colorIndex)), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, FontSize = fontSize ?? StyleSizes.Hint, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black), VerticalAlignment = VerticalAlignment.Center },
                },
            });
        return legend;
    }
}
