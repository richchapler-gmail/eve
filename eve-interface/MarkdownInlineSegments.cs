using System;
using System.Collections.Generic;

namespace maas;

// What a bubble's text becomes before it is inlines, so that every typed character surviving can be asserted by executing it.
// Line breaks are explicit segments because a bare carriage return inside a Run is at the mercy of the text stack.
public static class MarkdownInlineSegments
{
    public readonly record struct Segment(string Text, bool IsBold, bool IsLineBreak)
    {
        public static Segment Break() => new(string.Empty, false, true);

        public static Segment Of(string text, bool bold) => new(text, bold, false);
    }

    public static IReadOnlyList<Segment> Parse(string? text)
    {
        var segments = new List<Segment>();

        if (string.IsNullOrEmpty(text))
            return segments;

        foreach ((string line, bool isLast) in Lines(text))
        {
            AddInlines(segments, line);

            if (!isLast)
                segments.Add(Segment.Break());
        }

        return segments;
    }

    // CRLF is one break, not two. A prompt typed into the WinUI TextBox arrives with bare carriage
    // returns; one pasted from anywhere else arrives with CRLF. Both mean the same thing.
    private static IEnumerable<(string Line, bool IsLast)> Lines(string text)
    {
        int start = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c != '\r' && c != '\n')
                continue;

            yield return (text[start..i], false);

            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;

            start = i + 1;
        }

        yield return (text[start..], true);
    }

    // The bold rule is MarkdownBold's, the one reader of ** in Eve, so the bubble and the packed prompt agree on an unpaired marker.
    private static void AddInlines(List<Segment> segments, string text)
    {
        foreach (var piece in maas.Data.MarkdownBold.Split(text))
            AddRun(segments, piece.Text, piece.Marked);
    }

    private static void AddRun(List<Segment> segments, string text, bool bold)
    {
        if (string.IsNullOrEmpty(text))
            return;

        segments.Add(Segment.Of(text, bold));
    }
}
