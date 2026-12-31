using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace maas.Data;

// One packed memory as Not Sent's text says it: its score, both scores it kept the higher of, which won, and what it is, a saved statement or a past
// conversation. WordsSum is the words' arithmetic where the text kept it, "13.6091 ÷ 23.5339".
public sealed record RecallScoreLine(string Name, double Score, double? Words, double? Meaning, string Won, string What, string WordsSum = "")
{
    // Its score written as its sum, "W = (0.8200·3.1000) / 4.0000 = 0.6355 | P = 0.6100 | S = max(W, P) = 0.6355", where the text kept it.
    public string Equation { get; init; } = string.Empty;

    // The packed fact's tier, Gold, Silver or Bronze, where the text kept it; empty for a past conversation and for text from before tiers.
    public string Tier { get; init; } = string.Empty;

    // What matched it, in plain words; for text from before that was kept, what its winning score says, which names its words and not the rule.
    public string MatchReason { get; init; } = string.Empty;

    // Text kept before a memory was called a statement says "a saved fact".
    public bool IsStatement => What is "a saved statement" or "a saved fact";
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
    private static readonly Regex MemoryHeading = new(@"^Memory (?<place>\d+), (?<what>a saved (?:statement|fact)|a past conversation[^:]*): score (?<score>[\d.]+), from (?<won>its words|its meaning)$");
    private static readonly Regex WordsLine = new(@"^Its words: (?<value>[\d.]+)(?:, closest words (?<closest>.+))?");
    private static readonly Regex WordsSum = new(@"(?<sum>[\d.]+ ÷ [\d.]+) = (?<value>[\d.]+)$");
    private static readonly Regex MeaningLine = new(@"^Its meaning: (?<value>[\d.]+)");
    private static readonly Regex NotPackedLine = new(@"^(?<score>[\d.]+), a saved (?:statement|fact)(?: from .+?)?: ""(?<text>.*)""; (?:words|meaning) .*?; (?<why>.+)$");

    public static IReadOnlyList<RecallScoreLine> Read(string? notSent)
    {
        var lines = new List<RecallScoreLine>();
        string? name = null, what = null, won = null, sum = null, equation = null, tier = null, matched = null, closest = null;
        double score = 0;
        double? words = null, meaning = null;
        bool wordsPending = false;

        void Close()
        {
            if (name is not null)
                lines.Add(new RecallScoreLine(name, score, words, meaning, won ?? string.Empty, what ?? string.Empty, WordsSum: sum ?? string.Empty) { Equation = equation ?? string.Empty, Tier = tier ?? string.Empty, MatchReason = matched ?? MatchedBefore(won, closest) });
            name = sum = equation = tier = matched = closest = null;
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
            else if (name is not null && line.StartsWith(PackedPromptReport.EquationLabel, StringComparison.Ordinal))
                equation = line[PackedPromptReport.EquationLabel.Length..].Trim();
            else if (name is not null && line.StartsWith(PackedPromptReport.TierLabel, StringComparison.Ordinal))
                tier = line[PackedPromptReport.TierLabel.Length..].Trim();
            else if (name is not null && line.StartsWith(PackedPromptReport.MatchReasonLabel, StringComparison.Ordinal))
                matched = line[PackedPromptReport.MatchReasonLabel.Length..].Trim();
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
                {
                    words = Number(wordsValue.Groups["value"].Value);
                    closest = wordsValue.Groups["closest"].Value;
                }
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

    // "dogs 1, new york 0.83" as "Words: dogs, new york"; which rule matched those words was not kept.
    private static string MatchedBefore(string? won, string? closest)
        => won == "its meaning" ? RecallList.CosineSimilarity
            : string.IsNullOrEmpty(closest) ? "Words" : "Words: " + Regex.Replace(closest, @" [\d.]+(?=,|$)", string.Empty);

    // Read apart from Read, so the score lines it reads stay as they were; a memory that just missed has no line in them.
    public static IReadOnlyList<(double Score, string Text, string Why, string Tier)> ReadNotPacked(string? notSent)
    {
        var lines = new List<(double Score, string Text, string Why, string Tier)>();
        bool inSection = false;
        foreach (string raw in (notSent ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("Not packed", StringComparison.Ordinal))
            {
                inSection = true;
                continue;
            }
            if (inSection && NotPackedLine.Match(line) is { Success: true } next)
                lines.Add((Number(next.Groups["score"].Value), next.Groups["text"].Value, next.Groups["why"].Value, string.Empty));
            else if (inSection && lines.Count > 0 && line.StartsWith(PackedPromptReport.TierLabel, StringComparison.Ordinal))
                lines[^1] = lines[^1] with { Tier = line[PackedPromptReport.TierLabel.Length..].Trim() };
        }
        return lines;
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
