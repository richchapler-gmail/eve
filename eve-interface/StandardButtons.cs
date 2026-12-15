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
