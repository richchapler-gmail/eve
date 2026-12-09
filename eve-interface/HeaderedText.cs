using System.Collections.Generic;
using maas.Data;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace maas;

// Draws a list of headed parts into a TextBlock as "Header: value" with the header bold, parted by a dot or a new line, so the block wraps them like prose.
// An attached property because a TextBlock's inlines cannot be bound, and the parts differ from row to row.
public static class HeaderedText
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
        "Parts", typeof(IReadOnlyList<HeaderedPart>), typeof(HeaderedText), new PropertyMetadata(null, OnPartsChanged));

    public static IReadOnlyList<HeaderedPart>? GetParts(DependencyObject owner) => (IReadOnlyList<HeaderedPart>?)owner.GetValue(PartsProperty);

    public static void SetParts(DependencyObject owner, IReadOnlyList<HeaderedPart>? value) => owner.SetValue(PartsProperty, value);

    private static void OnPartsChanged(DependencyObject owner, DependencyPropertyChangedEventArgs change)
    {
        if (owner is not TextBlock block)
            return;

        block.Inlines.Clear();
        bool first = true;

        foreach (var part in change.NewValue as IReadOnlyList<HeaderedPart> ?? [])
        {
            if (!first)
                block.Inlines.Add(part.StartsLine ? new LineBreak() : new Run { Text = "  ·  " });

            // The header in the label's own colour and weight, not bold: bold is kept for what a reader acts on.
            block.Inlines.Add(new Run { Text = part.Header + ": ", FontWeight = FontWeights.SemiBold });
            block.Inlines.Add(new Run { Text = part.Value });
            first = false;
        }
    }
}
