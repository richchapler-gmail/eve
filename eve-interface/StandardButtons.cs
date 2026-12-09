using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// Every button built in code, an icon and a word in one of Styles.xaml's button styles, so a button made in code reads as one written in markup.
public static class StandardButtons
{
    public static Button Create(string glyph, string word, string name, bool accent = false)
        => Build(glyph, word, name, accent ? "StandardAccentButtonStyle" : "StandardButtonStyle", StyleSizes.Body);

    // A size down, for a row of buttons inside content, such as each Copy on a question.
    public static Button Small(string glyph, string word, string name)
        => Build(glyph, word, name, "SmallButtonStyle", StyleSizes.Hint);

    // The word first and its arrow after, for a button that goes on to the next page, such as Run > and Conversation >.
    public static Button Onward(string word, string name)
    {
        var button = Styled("StandardButtonStyle", name);
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center }, new FontIcon { Glyph = "\uE76C", FontSize = StyleSizes.Body } }
        };
        return button;
    }

    // A button with a narrow arrow beside it that opens its choices, as Re-Run's and Delete's on Evaluation: two standard buttons rather than a
    // SplitButton, whose own style measured apart from the bar's buttons and threw the bar's layout off.
    public static StackPanel WithChoices(Button main, string arrowName, MenuFlyout choices)
    {
        var arrow = Create("\uE70D", string.Empty, arrowName);
        arrow.Flyout = choices;
        arrow.IsEnabled = main.IsEnabled;
        main.IsEnabledChanged += (_, _) => arrow.IsEnabled = main.IsEnabled;
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { main, arrow } };
    }

    // Amber with white words while a choice is the costlier or the surprising one, as Threaded and acting as someone else are; else the style's own.
    public static void ShowCaution(Button button, bool caution)
    {
        if (caution)
        {
            button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xB4, 0x6A, 0x00));
            button.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
            return;
        }
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
    }

    private static Button Build(string glyph, string word, string name, string style, double iconSize)
    {
        var button = Styled(style, name);
        button.Content = Content(new FontIcon { Glyph = glyph, FontSize = iconSize }, word);
        return button;
    }

    private static Button Styled(string style, string name)
    {
        var button = new Button { Style = (Style)Application.Current.Resources[style], VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    private static StackPanel Content(UIElement icon, string word)
        => new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center } } };
}
