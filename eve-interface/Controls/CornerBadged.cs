using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// A box with its badge hanging off its bottom-right corner, half outside, so it covers nothing inside and the box keeps its size; the one
// placement for a badged box, from code through CornerBadge.WithCornerBadge and from XAML as this element around the box.
public sealed partial class CornerBadged : Grid
{
    // The same past the right edge as below it, half the room kept under the box, so the badge sits centred in the gap to the next box.
    public const double Overhang = 5;
    public const double ClearAbove = 8;

    public static readonly DependencyProperty BadgeProperty = DependencyProperty.Register(
        nameof(Badge), typeof(StatusBadge), typeof(CornerBadged), new PropertyMetadata(null, (d, _) => ((CornerBadged)d).Attach()));

    public StatusBadge? Badge
    {
        get => (StatusBadge?)GetValue(BadgeProperty);
        set => SetValue(BadgeProperty, value);
    }

    private Border? _backing;

    public CornerBadged()
    {
        Margin = new Thickness(0, 0, 0, Overhang * 2);
        // XAML may set Badge before the box is added, so it is attached again once the element is loaded.
        Loaded += (_, _) => Attach();
    }

    private void Attach()
    {
        if (Badge is not { } badge || _backing is not null || Children.Count == 0)
            return;
        // The box's foot is kept clear above the badge, so the badge never meets the last line inside.
        if (Children[0] is Border border)
            border.Padding = new Thickness(border.Padding.Left, border.Padding.Top, border.Padding.Right, border.Padding.Bottom + ClearAbove);
        badge.OnDarkSurface = false;
        badge.FontSize = StyleSizes.Hint;
        badge.Padding = new Thickness(6, 0, 6, 1);
        badge.CornerRadius = new CornerRadius(8);
        _backing = new Border
        {
            RequestedTheme = ElementTheme.Light,
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransform = new TranslateTransform { X = Overhang, Y = Overhang },
            Child = badge
        };
        Children.Add(_backing);
    }
}
