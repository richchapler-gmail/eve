using maas.Data;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace maas;

// Draws text into a TextBlock with its **bold** markers drawn as bold. An attached property because a TextBlock's inlines cannot be bound.
public static class MarkdownBoldText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(MarkdownBoldText), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject owner) => (string?)owner.GetValue(TextProperty);

    public static void SetText(DependencyObject owner, string? value) => owner.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject owner, DependencyPropertyChangedEventArgs change)
    {
        if (owner is not TextBlock block)
            return;

        block.Inlines.Clear();

        foreach (var segment in MarkdownBold.Split(change.NewValue as string))
            block.Inlines.Add(segment.Marked ? new Run { Text = segment.Text, FontWeight = FontWeights.Bold } : new Run { Text = segment.Text });
    }
}
