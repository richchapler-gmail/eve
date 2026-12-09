using System;
using System.Text;
using System.Text.RegularExpressions;

namespace maas.Data;

// Strips markdown from the display string and nowhere else, because the stored response is evidence and must stay as the model returned it.
// Applied once at the shared boundary on GraphResponse.Response so every reader gets clean text; it must be idempotent and is not a renderer.
public static class MarkdownPlainText
{
    // Label kept, URL dropped. The leading "!" of an image is consumed too, so an image does not
    // leave a stray exclamation mark where its alt text now sits.
    private static readonly Regex LinkPattern =
        new(@"!?\[([^\]\n]*)\]\([^)\n]*\)", RegexOptions.Compiled);

    // A fence is a whole line and is removed as one, rather than being turned into stray backticks
    // in the middle of the prose. The code inside it is content and stays.
    private static readonly Regex FenceLinePattern =
        new(@"^\s*(?:`{3,}|~{3,})\s*\w*\s*$", RegexOptions.Compiled);

    private static readonly Regex BlockquotePattern =
        new(@"^\s*(?:>\s?)+", RegexOptions.Compiled);

    private static readonly Regex HeadingPattern =
        new(@"^\s*#{1,6}\s+", RegexOptions.Compiled);

    private static readonly Regex BulletPattern =
        new(@"^(\s*)[-*+]\s+", RegexOptions.Compiled);

    private static readonly Regex NumberedPattern =
        new(@"^(\s*)\d+[.)]\s+", RegexOptions.Compiled);

    private static readonly Regex InlineCodePattern =
        new(@"`+([^`\n]*)`+", RegexOptions.Compiled);

    // Longest delimiter first. "***x***" matched by the two-character rule would leave a lone
    // asterisk on each side, so the three-character form has to be taken off before it is reachable.
    private static readonly Regex BoldItalicPattern =
        new(@"(\*\*\*|___)(?=\S)(.+?)(?<=\S)\1", RegexOptions.Compiled);

    private static readonly Regex BoldPattern =
        new(@"(\*\*|__)(?=\S)(.+?)(?<=\S)\1", RegexOptions.Compiled);

    private static readonly Regex ItalicAsteriskPattern =
        new(@"(?<!\*)\*(?!\*)(?=\S)([^*\n]+?)(?<=\S)\*(?!\*)", RegexOptions.Compiled);

    // The underscore form is guarded on both sides against word characters, because snake_case is
    // far more common in this corpus than underscore italics and must not be eaten by them.
    private static readonly Regex ItalicUnderscorePattern =
        new(@"(?<![\w_])_(?!_)(?=\S)([^_\n]+?)(?<=\S)_(?![\w_])", RegexOptions.Compiled);

    public static string Strip(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return string.Empty;

        string text = LinkPattern.Replace(markdown, "$1");
        text = StripLineMarkers(text);
        text = InlineCodePattern.Replace(text, "$1");
        text = BoldItalicPattern.Replace(text, "$2");
        text = BoldPattern.Replace(text, "$2");
        text = ItalicAsteriskPattern.Replace(text, "$1");
        text = ItalicUnderscorePattern.Replace(text, "$1");

        return text;
    }

    // Line-leading markers only. A hyphen mid-sentence is a hyphen and a "#" mid-sentence is a
    // number sign; only the start of a line makes either of them markup.
    private static string StripLineMarkers(string text)
    {
        string[] lines = text.Split('\n');
        var builder = new StringBuilder(text.Length);
        bool wroteAny = false;

        foreach (string rawLine in lines)
        {
            string line = rawLine.TrimEnd('\r');

            if (FenceLinePattern.IsMatch(line))
                continue;

            line = BlockquotePattern.Replace(line, string.Empty);
            line = HeadingPattern.Replace(line, string.Empty);
            line = BulletPattern.Replace(line, "$1");
            line = NumberedPattern.Replace(line, "$1");

            if (wroteAny)
                builder.Append('\n');

            builder.Append(line);
            wroteAny = true;
        }

        return builder.ToString();
    }
}
