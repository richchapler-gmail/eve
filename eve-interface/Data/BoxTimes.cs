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

    public const string BronzeChunk = "bronzeChunk";
    public const string SilverChunk = "silverChunk";
    public const string SilverNode = "silverNode";

    public static IReadOnlyList<string> Names => [.. Steps.Select(step => step.Name), BronzeChunk, SilverChunk, SilverNode];

    // follow_bronze's line in Logs says a turn's Silver chunks' own time in these words, since its whole time waits on the nodes too.
    public const string ChunksMadeIn = "chunks made in";

    private const int MostTurns = 200;

    // The milliseconds the turn kept; one not timed is left out.
    public static JsonObject Of(TranscriptExchange exchange)
    {
        var told = new JsonObject();
        foreach (var (name, step) in Steps)
            if (TurnTimingAnalysis.StageSpans(exchange.Timing).FirstOrDefault(span => span.Stage == step) is { } span)
                told[name] = span.Ms;
        if (exchange.SummarizedAt is { } landed && landed > exchange.Timestamp)
            told[BronzeChunk] = (long)(landed - exchange.Timestamp).TotalMilliseconds;
        return told;
    }

    // A kept text's own words for one step's time, and follow_bronze's line's for its two, each as the milliseconds; null where there are none.
    public static string StepMilliseconds(string step) => $"tolong(extract(@\"{step}: (\\d+) ms \\(\", 1, PackedPrompt))";
    public const string SilverNodeMilliseconds = "tolong(extract(@\"; nodes: .* (\\d+) ms\", 1, Message))";
    public const string SilverChunkMilliseconds = $"coalesce(tolong(extract(@\"{ChunksMadeIn} (\\d+) ms\", 1, Message)), iff(Message matches regex @\"; nodes: .* (\\d+) ms\", long(null), tolong(extract(@\", (\\d+) ms: \", 1, Message))))";

    // One row a source. A saying of a spoken call is sent minutes after it was said, and a turn chunked again long after, so neither is in Bronze's average; an older line, which gives one time for chunks and nodes, is in Silver's only where there were no nodes.
    public static string AverageQuery(string userId)
    {
        string user = KustoText.Quote(userId);
        string kept = string.Join(", ", Steps.Select(step => $"{step.Name} = avg({StepMilliseconds(step.Step)})"));
        return string.Join("\n",
        [
            "union",
            $"  ({EveTables.PackedPrompts} | where Created > ago(7d) and UserId == {user} | top {MostTurns} by Created desc | summarize {kept}),",
            $"  ({EveTables.Transcripts} | where Timestamp > ago(7d) and {TranscriptUser.Is(user)} | extend Kept = ingestion_time() | summarize Said = max(Timestamp), Kept = min(Kept) by TranscriptId | where Kept < Said + 1m | top {MostTurns} by Said desc",
            // What landed before the turn was sent is its prompt, kept as it was said, which nothing waited for.
            $"    | join kind=inner ({EveTables.Chunks} | where Created > ago(7d) and UserId == {user} | project TranscriptId, Written = ingestion_time()) on TranscriptId",
            $"    | where Written between (Said .. 10m) | summarize Landed = min(Written) by TranscriptId, Said | summarize {BronzeChunk} = avg((Landed - Said) / 1ms)),",
            $"  ({EveTables.Logs} | where Timestamp > ago(7d) and Message startswith \"{SilverMaking.FollowFunctionName}: turn\" and Message has \"Silver written\" | top {MostTurns} by Timestamp desc",
            $"    | summarize {SilverChunk} = avg({SilverChunkMilliseconds}), {SilverNode} = avg({SilverNodeMilliseconds}))",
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
