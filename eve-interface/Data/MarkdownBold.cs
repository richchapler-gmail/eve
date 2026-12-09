using System;
using System.Collections.Generic;

namespace maas.Data;

// Text cut at its **bold** markers so the screen can draw the bold, as the packed prompt's headers are written; the markers are dropped.
// An unpaired ** is left as typed, because a prompt that says "**" once meant the characters.
public static class MarkdownBold
{
    private const string Marker = "**";

    public static IReadOnlyList<TextSegment> Split(string? text)
    {
        string source = text ?? string.Empty;
        var segments = new List<TextSegment>();
        int at = 0;

        while (at < source.Length)
        {
            int open = source.IndexOf(Marker, at, StringComparison.Ordinal);
            int close = open < 0 ? -1 : source.IndexOf(Marker, open + Marker.Length, StringComparison.Ordinal);

            if (close < 0)
                break;

            if (open > at)
                segments.Add(new TextSegment(source[at..open], false));
            if (close > open + Marker.Length)
                segments.Add(new TextSegment(source[(open + Marker.Length)..close], true));

            at = close + Marker.Length;
        }

        if (at < source.Length)
            segments.Add(new TextSegment(source[at..], false));

        return segments;
    }
}
