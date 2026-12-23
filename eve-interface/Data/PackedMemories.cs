using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// One memory as packed: its place on the recall list, the score its heading carried where it carried one, and its lines, a chunk's one or a transcript's sides.
public sealed record PackedMemory(int Place, double? Score, IReadOnlyList<string> Lines)
{
    // The Prompt Chunk it was recalled for, "Prompt Chunk 2: what about the dogs"; empty for a prompt of one chunk.
    public string PromptChunk { get; init; } = string.Empty;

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
    private static readonly Regex Heading = new(@"^(?:----- Memory (?<place>\d+)(?: \(score: (?<score>[0-9.]+)\))?(?: (?<first>\(.+))?|(?<first>#(?<place>\d+), [A-Za-z]+ \([^()]*\): .*))$", RegexOptions.Compiled);

    // "(2026-12-08 06:46, Alex): what was said", as 1.2026.1208.804 packed a memory's lines; read still.
    private static readonly Regex SaidLine = new(@"^\((?<when>[^,()]+), (?<who>[^()]+)\): (?<said>.*)$", RegexOptions.Compiled);

    // "#1, Preference (202612061706): what was said", a memory's heading and first line as packed now.
    private static readonly Regex TightHeading = new(@"^#(?<place>\d+), (?<kind>[A-Za-z]+) \((?<when>[^()]*)\): (?<said>.*)$", RegexOptions.Compiled);

    // "(202612061706): Alex: what was said", a turn after the first inside a transcript's memory.
    private static readonly Regex TightTurn = new(@"^\((?<when>[^(),]*)\): (?<said>.+)$", RegexOptions.Compiled);

    public const string TranscriptKind = "Transcript";

    // Under a chunk no Silver covers yet, the turns said before its own, which it may lean on.
    public const string SaidBefore = "Said before it:";

    // Said before the memories, so a model reads them as recall that may miss rather than as context it must use.
    public const string Header = "Recalled memories, which may or may not bear on the prompt; use what fits and ignore the rest:";

    // Said instead before a prompt of several Prompt Chunks, so each is responded to and its own memories are read with it.
    // eve-documentation/DECISIONS.md#decision-each-prompt-chunk-is-recalled-for
    public const string EachHeader = "The prompt in its chunks: respond to each one. Under each are the memories recalled for it, which may or may not bear on it; use what fits and ignore the rest:";

    private static readonly Regex PromptChunkHeading = new(@"^Prompt Chunk \d+: ", RegexOptions.Compiled);

    public static string PromptChunkLine(int number, string text) => $"Prompt Chunk {number.ToString(CultureInfo.InvariantCulture)}: {OneLine(text)}";

    // Every Prompt Chunk's line in a Packed Prompt, in the order said, whether or not a memory was packed under it.
    public static IReadOnlyList<string> PromptChunkLines(string? packedPrompt)
        => (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).Where(line => PromptChunkHeading.IsMatch(line)).ToArray();

    // A transcript's turn, "(202612061706): Alex: said"; its place and kind are put before it when it leads its memory.
    public static string Said(string when, string who, string said) => $"({Stamp(when)}): {OneLine(who)}: {OneLine(said)}";

    // A chunk, "(202612061706): said", its kind on its heading.
    public static string Chunk(string when, string said) => $"({Stamp(when)}): {OneLine(said)}";

    // "#1, Preference", a memory's place and what it is, a kind in Proper Case.
    public static string HeadingOf(int place, string kind)
        => $"#{place.ToString(CultureInfo.InvariantCulture)}, {(kind.Length > 0 ? char.ToUpperInvariant(kind[0]) + kind[1..] : TranscriptKind)}";

    // A time as twelve digits, 202612061706, the zone left off; text that is not a time is kept as it is.
    private static readonly Regex Clock = new(@"^(?<y>\d{4})-(?<mo>\d{2})-(?<d>\d{2}) (?<h>\d{2}):(?<mi>\d{2})", RegexOptions.Compiled);
    public static string Stamp(string when)
        => Clock.Match(OneLine(when)) is { Success: true } at ? at.Groups["y"].Value + at.Groups["mo"].Value + at.Groups["d"].Value + at.Groups["h"].Value + at.Groups["mi"].Value : OneLine(when);

    // Twelve digits read back as the clock the screens show, 2026-12-06 17:06.
    private static string Unstamp(string when)
        => when.Length == 12 && when.All(char.IsDigit) ? $"{when[..4]}-{when[4..6]}-{when[6..8]} {when[8..10]}:{when[10..]}" : when;

    // The "----- Memory N" headings packed before 1.2026.1208.855 are still read, with a score as 1.2026.1207.559 packed them.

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
        if (lines.Count > 0 && lines[0].StartsWith("#", StringComparison.Ordinal) && TightHeading.Match(lines[0]) is { Success: true } tight)
        {
            string when = Unstamp(tight.Groups["when"].Value);
            string kind = tight.Groups["kind"].Value;
            if (kind != TranscriptKind)
                return [$"{when} · {kind.ToLowerInvariant()} · {tight.Groups["said"].Value}"];
            var turns = new List<string> { when, tight.Groups["said"].Value };
            foreach (string line in lines.Skip(1))
            {
                if (TightTurn.Match(line) is { Success: true } before)
                {
                    turns.Add(Unstamp(before.Groups["when"].Value));
                    turns.Add(before.Groups["said"].Value);
                }
                else
                    turns.Add(line);
            }
            return turns;
        }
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
        string promptChunk = string.Empty;
        foreach (string raw in (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            // The line of a new Prompt Chunk stands after a blank one, so the memory before it is already closed.
            if (open is null && PromptChunkHeading.IsMatch(line))
            {
                promptChunk = line;
                continue;
            }
            var heading = Heading.Match(line);
            if (heading.Success)
            {
                if (open is { } done)
                    memories.Add(new PackedMemory(done.Place, done.Score, done.Lines) { PromptChunk = promptChunk });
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
                memories.Add(new PackedMemory(reading.Place, reading.Score, reading.Lines) { PromptChunk = promptChunk });
                open = null;
            }
        }
        if (open is { } last)
            memories.Add(new PackedMemory(last.Place, last.Score, last.Lines) { PromptChunk = promptChunk });
        return memories;
    }

    // The packed prompt without its memories: the instructions in force and the question, wherever they stand.
    public static string Lead(string? packedPrompt)
    {
        var kept = new List<string>();
        bool inMemory = false;
        bool inChunks = false;
        foreach (string raw in (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line == Header)
                continue;
            if (line == EachHeader || (inChunks && !inMemory && PromptChunkHeading.IsMatch(line)))
            {
                inChunks = true;
                continue;
            }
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
