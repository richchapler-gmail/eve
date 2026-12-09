using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// A box that, pressed, shows its whole text over itself, as wide as it and as tall as the text needs up to most of the window, and closes on a
// press outside; nothing on the page moves. Set on the box in XAML with the text it holds.
public static class OverlayOnPress
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(OverlayOnPress), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject target) => (string?)target.GetValue(TextProperty);

    public static void SetText(DependencyObject target, string? value) => target.SetValue(TextProperty, value);

    private const double TallestOverlay = 480;

    // Reached even where the text inside can be selected, since selection handles the press first.
    private static readonly TappedEventHandler Open = (sender, _) =>
    {
        if (sender is FrameworkElement box && GetText(box) is { Length: > 0 } text)
            Show(box, text);
    };

    private static void OnTextChanged(DependencyObject target, DependencyPropertyChangedEventArgs change)
    {
        if (target is not FrameworkElement box)
            return;
        box.RemoveHandler(UIElement.TappedEvent, Open);
        box.AddHandler(UIElement.TappedEvent, Open, handledEventsToo: true);
        ToolTipService.SetToolTip(box, "Press to see it all");
    }

    private static void Show(FrameworkElement box, string text)
    {
        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, box.ActualWidth + 2));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, TallestOverlay));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 2, 14, 4)));
        presenter.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(4)));
        presenter.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto));
        var flyout = new Flyout
        {
            FlyoutPresenterStyle = presenter,
            Content = new TextBlock
            {
                Text = text,
                Width = box.ActualWidth - 20,
                FontSize = StyleSizes.Hint,
                LineHeight = 15,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
            },
        };
        // Its top left on the box's, so it reads as the box grown over the page rather than a window beside it.
        flyout.ShowAt(box, new FlyoutShowOptions { Position = new Windows.Foundation.Point(0, 0), ShowMode = FlyoutShowMode.Standard });
    }
}
