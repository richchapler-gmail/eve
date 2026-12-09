using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// The product's name as the logo writes it, in Segoe Script, wherever it stands as a word of its own on screen.
public static class EveName
{
    public const string Text = maas.Data.AssistantNames.Default;

    public static FontFamily Font => new("Segoe Script");

    // The name as a run of its own, for a line that says it among other words.
    public static Run AsRun() => new() { Text = Text, FontFamily = Font };

    // A line's runs, the name set in the logo's font where the text starts with it, "eve answered".
    public static void AddTo(InlineCollection inlines, string text, Windows.UI.Text.FontWeight weight)
    {
        if (text.StartsWith(Text, System.StringComparison.Ordinal) && (text.Length == Text.Length || !char.IsLetter(text[Text.Length])))
        {
            var name = AsRun();
            name.FontWeight = weight;
            inlines.Add(name);
            text = text[Text.Length..];
        }
        if (text.Length > 0)
            inlines.Add(new Run { Text = text, FontWeight = weight });
    }
}
