using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace maas.Data;

// One memory recall weighed, as Not Sent's text says it: packed or the next left out, its score, both scores it kept the higher of, which won or
// why it was left out, what it is, a saved fact or a past conversation, and, for one left out, its first words.
// WordsSum is the words' arithmetic where the text kept it, "13.6091 ÷ 23.5339".
public sealed record RecallScoreLine(string Name, bool Packed, double Score, double? Words, double? Meaning, string Won, string What, string Text = "", string WordsSum = "")
{
    // Its score written as its sum, "W = (0.8200·3.1000) / 4.0000 = 0.6355 | P = 0.6100 | S = max(W, P) = 0.6355", where the text kept it.
    public string Equation { get; init; } = string.Empty;

    public bool IsFact => What.StartsWith("a saved fact", System.StringComparison.Ordinal);
}

// An equation in its three named parts, each after its letter, for the Transcript page to set each name in bold: "= (0.82·3.1) / 4 = 0.64",
// "= 0.61" and "= max(W, P) = ", then the score alone; null when the text is not in that shape, so it is drawn as written.
public static class RecallEquation
{
    public static (string Words, string Meaning, string Formula, string Score)? Parts(string? equation)
    {
        string[] parts = (equation ?? string.Empty).Split(" | ");
        int scoreAt = parts.Length == 3 ? parts[2].LastIndexOf("= ", StringComparison.Ordinal) : -1;
        if (scoreAt < 0 || !parts[0].StartsWith("W = ", StringComparison.Ordinal) || !parts[1].StartsWith("P = ", StringComparison.Ordinal)
            || !parts[2].StartsWith("S = ", StringComparison.Ordinal))
            return null;
        return (parts[0][2..], parts[1][2..], parts[2][2..(scoreAt + 2)], parts[2][(scoreAt + 2)..]);
    }
}

// Not Sent's scores read back from the text a turn keeps, so the Transcript page draws each memory's score without a second record of it.
public static class RecallScoreLines
{
    private static readonly Regex MemoryHeading = new(@"^Memory (?<place>\d+), (?<what>a saved fact|a past conversation[^:]*): score (?<score>[\d.]+), from (?<won>its words|its meaning)$");
    private static readonly Regex WordsLine = new(@"^Its words: (?<value>[\d.]+)");
    private static readonly Regex WordsSum = new(@"(?<sum>[\d.]+ ÷ [\d.]+) = (?<value>[\d.]+)$");
    private static readonly Regex MeaningLine = new(@"^Its meaning: (?<value>[\d.]+)");
    private static readonly Regex NotPackedLine = new(@"^(?<score>[\d.]+), (?<what>a saved fact|a past conversation)(?: from .+? UTC)?: ""(?<text>.*)""; words (?<words>[\d.]+), meaning (?<meaning>[\d.]+); (?<why>.*)$");

    public static IReadOnlyList<RecallScoreLine> Read(string? notSent)
    {
        var lines = new List<RecallScoreLine>();
        string? name = null, what = null, won = null, sum = null, equation = null;
        double score = 0;
        double? words = null, meaning = null;
        bool wordsPending = false;

        void Close()
        {
            if (name is not null)
                lines.Add(new RecallScoreLine(name, true, score, words, meaning, won ?? string.Empty, what ?? string.Empty, WordsSum: sum ?? string.Empty) { Equation = equation ?? string.Empty });
            name = sum = equation = null;
            words = meaning = null;
            wordsPending = false;
        }

        foreach (string raw in (notSent ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (MemoryHeading.Match(line) is { Success: true } heading)
            {
                Close();
                name = "Memory " + heading.Groups["place"].Value;
                what = heading.Groups["what"].Value;
                won = heading.Groups["won"].Value;
                score = Number(heading.Groups["score"].Value);
            }
            else if (NotPackedLine.Match(line) is { Success: true } next)
            {
                Close();
                lines.Add(new RecallScoreLine("Not packed", false, Number(next.Groups["score"].Value), Number(next.Groups["words"].Value),
                    Number(next.Groups["meaning"].Value), next.Groups["why"].Value, next.Groups["what"].Value, next.Groups["text"].Value));
            }
            else if (line.StartsWith(PackedPromptReport.EquationLabel, StringComparison.Ordinal))
            {
                // A packed memory's equation belongs to the memory still open; a left-out one's to the line just read.
                string written = line[PackedPromptReport.EquationLabel.Length..].Trim();
                if (name is not null)
                    equation = written;
                else if (lines.Count > 0 && !lines[^1].Packed)
                    lines[^1] = lines[^1] with { Equation = written };
            }
            else if (name is not null && line.StartsWith("Its words:", StringComparison.Ordinal))
            {
                // "Its words: 13.6 ÷ 23.5 = 0.5783" is a sum, its score after the equals; "Its words: 0.58, closest…" is the score; the long
                // explanation has its sum on the next line.
                if (WordsSum.Match(line) is { Success: true } inline)
                {
                    words = Number(inline.Groups["value"].Value);
                    sum = inline.Groups["sum"].Value;
                }
                else if (WordsLine.Match(line) is { Success: true } wordsValue)
                    words = Number(wordsValue.Groups["value"].Value);
                else
                    wordsPending = true;
            }
            else if (name is not null && wordsPending && words is null && WordsSum.Match(line) is { Success: true } onItsLine)
            {
                words = Number(onItsLine.Groups["value"].Value);
                sum = onItsLine.Groups["sum"].Value;
                wordsPending = false;
            }
            else if (name is not null && MeaningLine.Match(line) is { Success: true } meaningValue)
                meaning = Number(meaningValue.Groups["value"].Value);
            else if (line.StartsWith("Not packed", StringComparison.Ordinal) || line.StartsWith("-----", StringComparison.Ordinal))
                Close();
        }
        Close();
        return lines;
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
