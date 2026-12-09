using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace maas;

public static class MarkdownInlineFormatter
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text",
        typeof(string),
        typeof(MarkdownInlineFormatter),
        new PropertyMetadata(string.Empty, OnTextChanged));

    public static string GetText(DependencyObject obj)
    {
        return (string)obj.GetValue(TextProperty);
    }

    public static void SetText(DependencyObject obj, string value)
    {
        obj.SetValue(TextProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBlock richTextBlock)
            return;

        richTextBlock.Blocks.Clear();
        var paragraph = new Paragraph();

        foreach (var segment in MarkdownInlineSegments.Parse(e.NewValue as string))
        {
            if (segment.IsLineBreak)
            {
                paragraph.Inlines.Add(new LineBreak());
                continue;
            }

            var run = new Run { Text = segment.Text };
            if (segment.IsBold)
                run.FontWeight = FontWeights.SemiBold;

            paragraph.Inlines.Add(run);
        }

        richTextBlock.Blocks.Add(paragraph);
    }
}
