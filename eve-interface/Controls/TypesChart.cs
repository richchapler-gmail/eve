using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using eve.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace eve.Controls;

// One lexicon's words as a single stacked bar, largest type first, each type in its own colour everywhere; a segment wide enough carries its
// label in white, and a smaller one is read by pointing at it.
public sealed class TypesChart : StackPanel
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<TypeCount>), typeof(TypesChart),
        new PropertyMetadata(null, (chart, _) => ((TypesChart)chart).Draw()));

    public IReadOnlyList<TypeCount>? Parts { get => (IReadOnlyList<TypeCount>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    public TypesChart() => Spacing = 4;

    private void Draw()
    {
        Children.Clear();
        var segments = (Parts ?? []).Select(part => (part.Part, part.Words))
            .Where(each => each.Words > 0).OrderByDescending(each => each.Words).ToArray();
        long total = segments.Sum(each => (long)each.Words);
        if (total == 0)
            return;
        var bar = new Grid { Height = 16 };
        var labels = new List<TextBlock>();
        foreach (var (part, words) in segments)
        {
            string text = $"{part} {words.ToString("N0", CultureInfo.InvariantCulture)} · {(double)words / total:P0}";
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(words, GridUnitType.Star) });
            var segment = new Grid { Background = TypeBrush(part) };
            var inside = new TextBlock { Text = text, FontSize = StyleSizes.Hint, Foreground = StyleBrushes.Named("BoxTextBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 0) };
            segment.Children.Add(inside);
            ToolTipService.SetToolTip(segment, text);
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(segment);
            labels.Add(inside);
        }
        // A label shows inside its segment only when it fits there whole; a smaller one is read by pointing at it.
        bar.SizeChanged += (_, _) =>
        {
            for (int index = 0; index < labels.Count; index++)
            {
                labels[index].Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                labels[index].Visibility = labels[index].DesiredSize.Width <= bar.ColumnDefinitions[index].ActualWidth ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        Children.Add(bar);
    }

    // A type's colour is named for its first tag in Styles.xaml, so a noun is the same colour on every lexicon's bar; a part that is no word type,
    // as GeoNames' kinds of place, is coloured Level<part>. Throwing here is thrown inside Parts' setter, which ends the app.
    private static Microsoft.UI.Xaml.Media.Brush TypeBrush(string part)
    {
        var type = WordTypes.All.FirstOrDefault(each => each.Label == part);
        string key = type.Value is { } value ? $"Type{value.Split(',')[0]}Brush" : $"Level{part}Brush";
        return Application.Current.Resources.TryGetValue(key, out object? brush) && brush is Microsoft.UI.Xaml.Media.Brush found ? found : StyleBrushes.Named("TypeXBrush");
    }
}
