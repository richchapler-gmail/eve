using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// How long each box of a drawn turn took, its own time and the week's average. Boxes one read or one step does together share its time, since it is not told apart.
public static class BoxTimes
{
    // Where a turn's own times go in it, and where the averages go beside it.
    public const string Field = "times";
    public const string AverageField = "averages";

    // What enrich_prompt times, each by the name the page asks for it by.
    public static readonly IReadOnlyList<(string Name, string Step)> Steps = [("embed", "embed prompt"), ("words", "parse and embed words"), (TinNode, NameThingsStep), (Match, "match nodes"), ("query", "query chunks"), ("pack", "pack prompt")];

    // Timed only where recall goes through nodes, so a test copy has none.
    public const string Match = "match";

    // Timed only while its prompt is in use, and part of the words' time, which waits for it.
    public const string TinNode = "tinNode";
    public const string NameThingsStep = "name things";

    // From the Packed Prompt handed over to the answer's arrival, what the person waited while it was thought of and written.
    public const string Response = "response";

    // Each tier's prompts at work, by the tier's own name; its waits are on the timeline and not in its time. decision-a-turns-time-is-drawn-on-one-scale
    private static readonly IReadOnlyList<PromptTable.Tier> Tiers = [PromptTable.BronzeChunk, PromptTable.BronzeNode, PromptTable.SilverChunk, PromptTable.SilverNode, PromptTable.SilverEdge, PromptTable.GoldChunk, PromptTable.GoldNode, PromptTable.GoldEdge];
    public static readonly string BronzeChunk = OfTier(PromptTable.BronzeChunk.Name), BronzeNode = OfTier(PromptTable.BronzeNode.Name);

    public static IReadOnlyList<string> Names => [.. Steps.Select(step => step.Name), Response, .. Tiers.Select(tier => OfTier(tier.Name))];

    private static string OfTier(string tier) => char.ToLowerInvariant(tier[0]) + tier[1..].Replace(" ", string.Empty, StringComparison.Ordinal);
    // The same in Data Explorer, so a tier made later is counted without being named here.
    private const string OfTierColumn = "strcat(tolower(substring(Tier, 0, 1)), replace_string(substring(Tier, 1), ' ', ''))";

    // What a step of the timeline goes by; empty for one no box is for.
    public static string NameOf(string step)
        => Steps.FirstOrDefault(each => each.Step == step).Name ?? (Tiers.Any(tier => tier.Name == step) ? OfTier(step) : string.Empty);

    // An answer later than this after its prompt was packed is not that prompt's.
    public static readonly TimeSpan LongestAnswer = TimeSpan.FromMinutes(30);

    private const int MostTurns = 200;

    // The milliseconds the turn kept; one not timed is left out.
    public static JsonObject Of(TranscriptExchange exchange, TurnTimeline timeline)
    {
        var told = new JsonObject();
        foreach (var (name, step) in Steps)
            if (TurnTimingAnalysis.StageSpans(exchange.Timing).FirstOrDefault(span => span.Stage == step) is { } span)
                told[name] = span.Ms;
        if (exchange.Timestamp - exchange.PackedPromptAt is { } waited && waited >= TimeSpan.Zero && waited <= LongestAnswer)
            told[Response] = (long)waited.TotalMilliseconds;
        // The dictionaries' nodes are made as the turn lands; a prompt's stand in their place.
        if (exchange.NodesMadeInMs is { } made)
            told[BronzeNode] = made;
        foreach (var tier in timeline.Rows.Skip(1).SelectMany(row => row.Steps).Concat(timeline.Later).GroupBy(step => step.Name, StringComparer.Ordinal))
            told[NameOf(tier.Key)] = tier.Sum(step => step.Ms);
        return told;
    }

    // A kept text's own words for one step's time, as the milliseconds; null where there are none.
    public static string StepMilliseconds(string step) => $"tolong(extract(@\"{step}: (\\d+) ms \\(\", 1, PackedPrompt))";

    // How long each answer took, from a set of turns with the hash of what was asked, each paired with the last Packed Prompt made for the same words.
    public static string AsHash(string prompt) => $"hash(trim(@'\\s+', {prompt}))";
    public static string AnswersQuery(string turns, string packed)
        => $"{packed} | project Created, Words = {AsHash("Prompt")} | join kind=inner ({turns} | where isnotnull(Words) | project TranscriptId, At, Words) on Words"
            + $" | where Created between ((At - {(int)LongestAnswer.TotalMinutes}m) .. At) | summarize Packed = max(Created) by TranscriptId, At | project At, Value = todouble((At - Packed) / 1ms)";

    // How long each tier's prompts were at work in each making, from the calls its steps kept: those asked side by side are counted once, and no wait is.
    public static string WorkQuery(string steps)
        => $"{steps} | where isnotnull(Milliseconds) and isnotnull(AskedAt) | summarize Ended = max(AskedAt + Milliseconds * 1ms) by Making = strcat(Tier, '|', tostring(Made)), Tier, Made, AskedAt\n"
            + "    | sort by Making asc, AskedAt asc | scan declare (Until: datetime, Work: real = 0.0) with (step each: true => Work = iff(Making == each.Making, max_of(0.0, (Ended - max_of(AskedAt, each.Until)) / 1ms), (Ended - AskedAt) / 1ms), Until = iff(Making == each.Making, max_of(Ended, each.Until), Ended);)\n"
            + $"    | summarize Value = sum(Work) by Tier, Made | project At = Made, Name = strcat({OfTierColumn}, '{TurnAverages.TimeOf(string.Empty)}'), Value";

    // What the boxes of an answer took over the last week, one row a source; the tiers' are on Statistics alone.
    public static string AverageQuery(string userId)
    {
        string user = KustoText.Quote(userId);
        string kept = string.Join(", ", Steps.Select(step => $"{step.Name} = avg({StepMilliseconds(step.Step)})"));
        return string.Join("\n",
        [
            $"let Packed = materialize({EveTables.PackedPrompts} | where Created > ago(7d) and UserId == {user} | top {MostTurns} by Created desc);",
            $"let Turns = {EveTables.Transcripts} | where Timestamp > ago(7d) and {TranscriptUser.Is(user)} and isnotempty(Prompt) | summarize At = min(Timestamp), Words = take_any({AsHash("Prompt")}) by TranscriptId;",
            "union",
            $"  (Packed | summarize {kept}),",
            $"  ({AnswersQuery("Turns", "Packed")} | summarize {Response} = avg(Value))",
        ]);
    }

    public static JsonObject Averages(IReadOnlyList<KustoRow> rows)
    {
        var told = new JsonObject();
        foreach (string name in Names)
            if (rows.Select(row => row.Number(name)).FirstOrDefault(value => value is not null) is { } average && double.IsFinite(average))
                told[name] = (long)Math.Round(average);
        return told;
    }
}
