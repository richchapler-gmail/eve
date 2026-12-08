using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace eve.Data;

// One memory as packed: its place on the recall list, the score its heading carried where it carried one, and its lines, a chunk's one or a transcript's sides.
public sealed record PackedMemory(int Place, double? Score, IReadOnlyList<string> Lines)
{
    // A chunk is one line, "2026-12-06 17:06 UTC · preference · …"; a transcript is its time and then a line for each side.
    public bool IsChunk => Lines.Count == 1 && Lines[0].Split(" · ", 3).Length == 3;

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
    private static readonly Regex Heading = new(@"^----- Memory (?<place>\d+)(?: \(score: (?<score>[0-9.]+)\))?(?: (?<first>\(.+))?$", RegexOptions.Compiled);

    // "(2026-12-08 06:46, Alex): what was said": when and who, or when and a chunk's kind, before what was said.
    private static readonly Regex SaidLine = new(@"^\((?<when>[^,()]+), (?<who>[^()]+)\): (?<said>.*)$", RegexOptions.Compiled);

    // A line said, "(when, who): said", the first of a memory on its heading; a chunk's kind stands where a turn's speaker does.
    public static string Said(string when, string who, string said) => $"({OneLine(when)}, {OneLine(who)}): {OneLine(said)}";

    // The score is the report's, not the model's, so the heading is the place alone; a heading with a score is still read, as 1.2026.1207.559 packed it.
    public static string HeadingOf(int place) => $"----- Memory {place.ToString(CultureInfo.InvariantCulture)}";

    // A speaker's name is short, so "who: said" is told from a time by how near its colon comes.
    public const int LongestName = 40;

    // One side of a turn on one line, so line breaks in what was said become single spaces.
    public static string Side(string who, string said) => $"{OneLine(who)}: {OneLine(said)}";

    // A display name without the sign-in some carry after it in parentheses.
    public static string NameOnly(string? name)
    {
        string text = OneLine(name);
        int open = text.IndexOf(" (", StringComparison.Ordinal);
        return open > 0 && text.EndsWith(')') ? text[..open] : text;
    }

    public static string OneLine(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static bool Holds(string? packedPrompt)
        => (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Any(line => Heading.IsMatch(line.Trim()));

    // Each memory in the order packed, its lines up to the next heading or blank line, so what follows the last memory is not read as part of it.
    // A memory packed "(when, who): said" is read as the lines packed before it, "when" then "who: said", or a chunk's "when · kind · said", so
    // every reader reads both.
    public static IReadOnlyList<PackedMemory> Read(string? packedPrompt)
        => ReadAsPacked(packedPrompt).Select(memory => memory with { Lines = AsLines(memory.Lines) }).ToList();

    private static IReadOnlyList<string> AsLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 1 && SaidLine.Match(lines[0]) is { Success: true } only && ChunkKinds.All.Contains(only.Groups["who"].Value))
            return [$"{only.Groups["when"].Value} · {only.Groups["who"].Value} · {only.Groups["said"].Value}"];
        var read = new List<string>();
        foreach (string line in lines)
        {
            if (SaidLine.Match(line) is { Success: true } said)
            {
                read.Add(said.Groups["when"].Value);
                read.Add($"{said.Groups["who"].Value}: {said.Groups["said"].Value}");
            }
            else
                read.Add(line);
        }
        return read;
    }

    private static IReadOnlyList<PackedMemory> ReadAsPacked(string? packedPrompt)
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
                    heading.Groups["first"].Success ? new List<string> { heading.Groups["first"].Value } : new List<string>());
                continue;
            }
            if (open is { } reading)
            {
                if (line.Length > 0)
                {
                    reading.Lines.Add(line);
                    continue;
                }
                memories.Add(new PackedMemory(reading.Place, reading.Score, reading.Lines));
                open = null;
            }
        }
        if (open is { } last)
            memories.Add(new PackedMemory(last.Place, last.Score, last.Lines));
        return memories;
    }

    // The packed prompt without its memories: the instructions in force and the question, wherever they stand.
    public static string Lead(string? packedPrompt)
    {
        var kept = new List<string>();
        bool inMemory = false;
        foreach (string raw in (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (Heading.IsMatch(line))
                inMemory = true;
            else if (line.Length == 0)
                inMemory = false;
            if (!inMemory)
                kept.Add(raw);
        }
        return string.Join("\n", kept).Trim();
    }
}
