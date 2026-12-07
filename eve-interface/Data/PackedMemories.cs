using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace eve.Data;

// One memory as packed: its place on the recall list, the score its heading carried where it carried one, and its lines, a chunk's one or a transcript's sides.
public sealed record PackedMemory(int Place, double? Score, IReadOnlyList<string> Lines)
{
    // A chunk's line starts with the day alone, "2026-12-06 · preference · …"; a transcript's with the minute it was said.
    public bool IsChunk => Lines.Count == 1 && Lines[0].Split(" · ", 3) is { Length: 3 } parts && (parts[0] == "undated" || parts[0].Trim().Length == 10);

    // A transcript's sides as when, who and what was said: a turn's time stands on a line of its own above its sides, "who: said"; the
    // "when · who: said" lines 1.2026.1207.559 packed are read too.
    public IReadOnlyList<(string When, string Who, string Said)> Rows
    {
        get
        {
            if (IsChunk)
                return [];
            var rows = new List<(string, string, string)>();
            string when = string.Empty;
            foreach (string line in Lines)
            {
                string side = line;
                int dot = line.IndexOf(" · ", StringComparison.Ordinal);
                int colon = line.IndexOf(": ", StringComparison.Ordinal);
                if (dot > 0 && (colon < 0 || dot < colon))
                {
                    when = line[..dot];
                    side = line[(dot + 3)..];
                    colon = side.IndexOf(": ", StringComparison.Ordinal);
                }
                if (colon > 0 && colon <= PackedMemories.LongestName)
                    rows.Add((when, side[..colon], side[(colon + 2)..]));
                else
                    when = line;
            }
            return rows;
        }
    }
}

// The recalled memories of a Packed Prompt, transcripts and chunks alike, in the order the recall list ranked them, each under a heading with its
// place, written by Enrich and read back by the screens. eve-documentation/DECISIONS.md#decision-the-packed-prompt-packs-memories-in-list-order
public static class PackedMemories
{
    private static readonly Regex Heading = new(@"^----- Memory (?<place>\d+)(?: \(score: (?<score>[0-9.]+)\))?$", RegexOptions.Compiled);

    // The score is the report's, not the model's, so the heading is the place alone; a heading with a score is still read, as 1.2026.1207.559 packed it.
    public static string HeadingOf(int place) => $"----- Memory {place.ToString(CultureInfo.InvariantCulture)}";

    // A speaker's name is short, so "who: said" is told from a time by how near its colon comes.
    public const int LongestName = 40;

    // One side of a turn on one line, so line breaks in what was said become single spaces.
    public static string Side(string who, string said) => $"{OneLine(who)}: {OneLine(said)}";

    public static string OneLine(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static bool Holds(string? packedPrompt)
        => (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Any(line => Heading.IsMatch(line.Trim()));

    // Each memory in the order packed, its lines up to the next heading or blank line.
    public static IReadOnlyList<PackedMemory> Read(string? packedPrompt)
    {
        var memories = new List<PackedMemory>();
        (int Place, double? Score, List<string> Lines)? open = null;
        foreach (string raw in (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            var heading = Heading.Match(line);
            if (heading.Success)
            {
                if (open is { } done)
                    memories.Add(new PackedMemory(done.Place, done.Score, done.Lines));
                open = (int.Parse(heading.Groups["place"].Value, CultureInfo.InvariantCulture),
                    heading.Groups["score"].Success && double.TryParse(heading.Groups["score"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double score) ? score : null,
                    new List<string>());
                continue;
            }
            if (open is { } reading && line.Length > 0)
                reading.Lines.Add(line);
        }
        if (open is { } last)
            memories.Add(new PackedMemory(last.Place, last.Score, last.Lines));
        return memories;
    }

    // The packed prompt above its first memory: the question and the instructions in force.
    public static string Lead(string? packedPrompt)
    {
        var lines = (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n');
        int first = Array.FindIndex(lines, line => Heading.IsMatch(line.Trim()));
        return (first < 0 ? string.Join("\n", lines) : string.Join("\n", lines.Take(first))).TrimEnd();
    }
}
