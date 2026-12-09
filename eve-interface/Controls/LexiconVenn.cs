using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace maas.Controls;

// Four ellipses, one per lexicon, each region labelled with the words exactly those lexicons hold; four circles cannot show every region,
// four ellipses at these places can.
public sealed class LexiconVenn : Canvas
{
    private const double Side = 300;
    private const double Major = 0.35, Minor = 0.2;
    private static readonly (double X, double Y, double Angle)[] Ellipses = [(0.35, 0.53, 45), (0.5, 0.43, 45), (0.5, 0.43, 135), (0.65, 0.53, 135)];
    private static readonly IReadOnlyDictionary<int, (double X, double Y)> Middles = RegionMiddles();

    public LexiconVenn()
    {
        Width = Side;
        Height = Side * 0.92;
    }

    // Each lexicon's name, its brush named for it in Styles.xaml, and the regions by mask as LexiconCounts.Overlaps gives them.
    public void Show(IReadOnlyList<string> lexicons, IReadOnlyList<int> regions)
    {
        Children.Clear();
        for (int index = 0; index < Math.Min(lexicons.Count, Ellipses.Length); index++)
        {
            var (x, y, angle) = Ellipses[index];
            var shape = new Ellipse
            {
                Width = 2 * Major * Side, Height = 2 * Minor * Side,
                Fill = StyleBrushes.Named($"Lexicon{lexicons[index]}Brush"), Stroke = StyleBrushes.Named("HintBrush"), StrokeThickness = 1,
                RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5), RenderTransform = new RotateTransform { Angle = angle }
            };
            SetLeft(shape, (x - Major) * Side);
            SetTop(shape, (y - Minor) * Side);
            Children.Add(shape);
            double radians = angle * Math.PI / 180;
            Place(new TextBlock { Text = lexicons[index], FontSize = StyleSizes.Body, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = StyleBrushes.Named("TableNameBrush") },
                x - (Major + 0.04) * Math.Cos(radians), y - (Major + 0.04) * Math.Sin(radians));
        }
        foreach (var (mask, (x, y)) in Middles)
            if (mask < regions.Count)
            {
                var count = new TextBlock { Text = regions[mask].ToString("N0", CultureInfo.InvariantCulture), FontSize = StyleSizes.Hint, Foreground = StyleBrushes.Named("TextBrush") };
                ToolTipService.SetToolTip(count, maas.Data.LexiconCounts.Region(regions[mask], mask, lexicons));
                Place(count, x, y);
            }
    }

    private void Place(TextBlock text, double x, double y)
    {
        text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(text, x * Side - text.DesiredSize.Width / 2);
        SetTop(text, y * Side - text.DesiredSize.Height / 2);
        Children.Add(text);
    }

    // The middle of each region, found once by sampling the square: the average of the points inside exactly that region's ellipses.
    private static IReadOnlyDictionary<int, (double X, double Y)> RegionMiddles()
    {
        var sums = new Dictionary<int, (double X, double Y, int N)>();
        const int steps = 160;
        for (int i = 0; i < steps; i++)
            for (int j = 0; j < steps; j++)
            {
                double x = (i + 0.5) / steps, y = (j + 0.5) / steps;
                int mask = Enumerable.Range(0, Ellipses.Length).Where(k => Inside(x, y, Ellipses[k])).Sum(k => 1 << k);
                if (mask == 0)
                    continue;
                var sum = sums.GetValueOrDefault(mask);
                sums[mask] = (sum.X + x, sum.Y + y, sum.N + 1);
            }
        return sums.ToDictionary(pair => pair.Key, pair => (pair.Value.X / pair.Value.N, pair.Value.Y / pair.Value.N));
    }

    private static bool Inside(double x, double y, (double X, double Y, double Angle) ellipse)
    {
        double radians = ellipse.Angle * Math.PI / 180, dx = x - ellipse.X, dy = y - ellipse.Y;
        double along = dx * Math.Cos(radians) + dy * Math.Sin(radians), across = -dx * Math.Sin(radians) + dy * Math.Cos(radians);
        return along * along / (Major * Major) + across * across / (Minor * Minor) <= 1;
    }
}
