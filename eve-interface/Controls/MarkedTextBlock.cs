using System.Collections.Generic;
using maas.Data;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace maas.Controls;

// Text with some pieces in bold, bound from a list of segments, because a TextBlock's Inlines cannot be bound.
public sealed class MarkedTextBlock : ContentControl
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IReadOnlyList<TextSegment>),
        typeof(MarkedTextBlock),
        new PropertyMetadata(null, (owner, _) => ((MarkedTextBlock)owner).Draw()));

    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

    public MarkedTextBlock() => Content = _text;

    public IReadOnlyList<TextSegment>? Segments
    {
        get => (IReadOnlyList<TextSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    private void Draw()
    {
        _text.FontSize = FontSize;
        _text.Foreground = Foreground;
        _text.Inlines.Clear();

        foreach (var segment in Segments ?? [])
            _text.Inlines.Add(new Run { Text = segment.Text, FontWeight = segment.Marked ? FontWeights.Bold : FontWeights.Normal });
    }
}
