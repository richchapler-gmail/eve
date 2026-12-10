using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// One lexicon's words, or a gazetteer's places, by type, drawn through eve's one BarChart, so it reads as every other bar chart does.
public sealed class TypesChart : StackPanel
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IReadOnlyList<TypeCount>), typeof(TypesChart),
        new PropertyMetadata(null, (chart, _) => ((TypesChart)chart).Draw()));

    public IReadOnlyList<TypeCount>? Parts { get => (IReadOnlyList<TypeCount>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    private void Draw()
    {
        Children.Clear();
        var parts = (Parts ?? []).Where(part => part.Words > 0).ToArray();
        long total = parts.Sum(part => (long)part.Words);
        if (total == 0)
            return;
        Children.Add(new BarChart
        {
            // Each type's count alone: a lexicon's share of nouns says nothing a reader acts on, and the bar already shows the proportion.
            Parts = parts.Select(part => new ChartPart($"{part.Part} {part.Words.ToString("N0", CultureInfo.InvariantCulture)}", part.Words)).ToArray(),
        });
    }
}
