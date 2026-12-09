using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace maas.Controls;

// A text one line tall until pressed, then as many lines as it needs, and one again when pressed again, set on a TextBlock in XAML.
// Pressing reaches it even where its text can be selected, since selection handles the press first.
public static class ExpandOnPress
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(ExpandOnPress), new PropertyMetadata(false, OnIsOnChanged));

    public static bool GetIsOn(DependencyObject target) => (bool)target.GetValue(IsOnProperty);

    public static void SetIsOn(DependencyObject target, bool value) => target.SetValue(IsOnProperty, value);

    private static readonly TappedEventHandler Toggle = (sender, _) =>
    {
        if (sender is TextBlock text)
            Show(text, text.MaxLines == 1);
    };

    private static void OnIsOnChanged(DependencyObject target, DependencyPropertyChangedEventArgs change)
    {
        if (target is not TextBlock text)
            return;
        text.RemoveHandler(UIElement.TappedEvent, Toggle);
        if (change.NewValue is true)
        {
            Show(text, whole: false);
            text.AddHandler(UIElement.TappedEvent, Toggle, handledEventsToo: true);
        }
    }

    public static void Show(TextBlock text, bool whole)
    {
        text.MaxLines = whole ? 0 : 1;
        text.TextTrimming = whole ? TextTrimming.None : TextTrimming.CharacterEllipsis;
    }
}
