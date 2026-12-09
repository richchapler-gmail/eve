using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// A filter: the box it holds, with a funnel drawn inside the box at its left, where FilterTextBoxStyle and FilterComboBoxStyle leave room for it.
public sealed class FilterField : Grid
{
    private readonly FontIcon _funnel = new()
    {
        Glyph = "",
        FontSize = StyleSizes.Body,
        Margin = new Thickness(10, 0, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    public FilterField()
    {
        VerticalAlignment = VerticalAlignment.Center;
        _funnel.Foreground = StyleBrushes.Named("HintBrush");
        // Added last, after the box from markup, so it is drawn over the box rather than under it.
        Loaded += (_, _) =>
        {
            if (!Children.Contains(_funnel))
                Children.Add(_funnel);
        };
    }
}
