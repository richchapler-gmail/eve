using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One recorded turn as the Transcripts page draws it, every section the desktop's turn box shows worked out here from the same readers, so the
// web page only lays out what this says and never reads a Packed Prompt or a score line itself.
public static class TranscriptTurnView
{
    public const string FunctionName = "get_transcript_turn";

    private const int PulledLength = 60;

    public static JsonObject Of(TranscriptExchange exchange, DateTimeOffset now, TimeSpan? usual, IReadOnlyList<Instruction>? instructions = null, JsonObject? made = null, IReadOnlyList<PromptSteps.Step>? steps = null, NodeTypeBadges? types = null)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        var vectors = exchange.Vectors;
        bool summarized = exchange.PromptChunks.Count > 0 || exchange.ResponseChunks.Count > 0;
        bool summarizing = !summarized && now - exchange.Timestamp < TranscriptExchange.StillSummarizing;
        string summarizingText = usual is { } typical ? $"Chunking: usually {Math.Max(1, (int)Math.Round(typical.TotalSeconds))}s" : "Chunking";
        string missing = summarized ? TranscriptVectors.NoFacts : summarizing ? summarizingText : TranscriptVectors.Pending;

        bool hasPacked = exchange.PackedPrompt.Length > 0;
        var (sent, notSent) = PackedPromptReport.Halves(PackedPromptReport.WithoutHeading(exchange.PackedPrompt));
        var memories = PackedMemories.Read(sent);
        var timeline = TurnTimingAnalysis.WithPrompts(TurnTimingAnalysis.Timeline(exchange.Timing, exchange.Timestamp, exchange.SummarizedAt, exchange.PackedPromptAt), steps ?? []);
        var scoreLines = RecallScoreLines.Read(notSent);
        var scores = scoreLines.Select(line => (Place: Place(line), Score: Score(line, memories))).ToList();

        return new JsonObject
        {
            ["timestamp"] = Utc(exchange.Timestamp),
            ["exchangeId"] = exchange.ExchangeId,
            ["headline"] = exchange.Timing.HasTimings ? TurnTimingAnalysis.Seconds(TurnTimingAnalysis.AnswerMs(exchange.Timing)) : "",
            ["prompt"] = Side(TranscriptPlaceholders.Prompt(exchange.Prompt, exchange.Pasted), exchange.Prompt.Trim().Length > 0 ? vectors.PromptCell : "",
                exchange.PromptEntities, exchange.PromptChunks, exchange.PromptTiers,
                missing, summarizing, TranscriptLanes.UserSummaryAuthor, PromptCorrection.Read(exchange.PackedPrompt, hasPacked)),
            ["response"] = Side(MarkdownPlainText.Strip(exchange.Response), vectors.ResponseCell,
                exchange.ResponseEntities, exchange.ResponseChunks, exchange.ResponseTiers,
                missing, summarizing, TranscriptLanes.EveSummaryAuthor),
            ["made"] = made,
            ["tin"] = hasPacked && TinNaming.Read(exchange.PackedPrompt) is { } tin ? new JsonObject { ["names"] = Strings(tin.Names), ["why"] = tin.Why } : null,
            ["path"] = Path(exchange.PackedPrompt, hasPacked, types ?? NodeTypeBadges.None),
            // Each memory packed carries its own why, its score line, so the page shows it on the pill rather than in a box of its own.
            ["packed"] = new JsonObject
            {
                ["has"] = hasPacked,
                ["instructions"] = Strings(hasPacked ? PackedInstructions.Of(sent) : []),
                ["instructionsFor"] = Strings(hasPacked && instructions is not null
                    ? InstructionTable.WhoseWhenPacked(PackedInstructions.Of(sent), instructions, exchange.UserId, exchange.PackedPromptAt ?? exchange.Timestamp) : []),
                ["memories"] = new JsonArray((hasPacked ? PackedMemoryPills.Of(sent) : []).Select(pill => (JsonNode?)new JsonObject
                {
                    ["kind"] = pill.Kind, ["chunk"] = pill.Chunk, ["tip"] = pill.Tip,
                    ["why"] = scores.FirstOrDefault(score => score.Place == pill.Place && pill.Place > 0).Score?.DeepClone()
                }).ToArray()),
                // The math of a prompt of several Prompt Chunks: each chunk, the memories packed under it, and every one's score for each chunk.
                ["promptChunks"] = new JsonArray((hasPacked ? PromptChunkSums.Of(sent, scoreLines) : []).Select(chunk => (JsonNode?)new JsonObject
                {
                    ["number"] = chunk.Number, ["text"] = chunk.Text,
                    ["memories"] = new JsonArray(chunk.Memories.Select(memory => (JsonNode?)new JsonObject
                    {
                        ["place"] = memory.Place, ["kind"] = memory.Kind, ["chunk"] = memory.Chunk, ["scores"] = Strings(memory.Scores), ["sum"] = memory.Sum, ["summed"] = memory.Summed, ["matchReason"] = memory.MatchReason
                    }).ToArray())
                }).ToArray()),
                ["text"] = hasPacked ? RunReview.PackedMarkdown(PackedMemories.Lead(PackedInstructions.Without(sent))) : TranscriptPlaceholders.PackedPromptMissing(exchange.PackerVersion.Length > 0),
                // Word for word as it was handed to the model that answered.
                ["whole"] = hasPacked ? sent : "",
                ["why"] = notSent.Length > 0 ? TranscriptPlaceholders.WhyBrief(notSent) : TranscriptPlaceholders.WhyPacked(hasPacked),
                ["notPacked"] = new JsonArray(RecallScoreLines.ReadNotPacked(notSent).Select(line => (JsonNode?)new JsonObject { ["score"] = line.Score, ["text"] = line.Text, ["why"] = line.Why, ["tier"] = line.Tier }).ToArray())
            },
            ["timeline"] = Timeline(timeline),
            [BoxTimes.Field] = BoxTimes.Of(exchange),
            ["footer"] = new JsonArray(string.IsNullOrWhiteSpace(exchange.Analyze) ? []
                : [new JsonObject { ["header"] = TurnTimingAnalysis.DisplayName(TurnTimings.Analyze), ["value"] = exchange.Analyze }])
        };
    }

    // A side's text, then the prompt the parse read, then what parsing found, then its Bronze chunks and the Silver and Gold made from them, each
    // with its tier as the medallion badge; the old prose summary is never shown, since chunks replaced it.
    private static JsonObject Side(string text, string vectorCell, IReadOnlyList<EntityShown> entities, IReadOnlyList<ChunkShown> chunks,
        IReadOnlyList<ChunkShown> tiers, string missing, bool chunksSpinning, string author, PromptCorrectionShown? corrected = null)
        => new()
        {
            ["text"] = text,
            ["corrected"] = corrected is null ? null : new JsonObject
            {
                ["state"] = corrected.State,
                ["parts"] = new JsonArray(corrected.Parts.Select(part => (JsonNode?)new JsonObject { ["text"] = part.Text, ["changed"] = part.Changed }).ToArray()),
                ["fixes"] = new JsonArray(corrected.Fixes.Select(fix => (JsonNode?)(fix.From + PromptCorrection.Arrow + fix.To)).ToArray())
            },
            ["vector"] = vectorCell,
            ["entities"] = new JsonArray(entities.Select(entity => (JsonNode?)new JsonObject { ["entity"] = entity.Entity, ["kind"] = entity.Kind, ["tip"] = entity.Tip, ["line"] = entity.Line }).ToArray()),
            ["chunks"] = new JsonArray(chunks.Concat(tiers.OrderBy(tier => tier.Position)).Select(chunk => (JsonNode?)new JsonObject { ["chunk"] = chunk.Chunk, ["kind"] = chunk.Kind, ["tip"] = chunk.Tip, ["tier"] = chunk.Tier,
                ["key"] = chunk.Tier == ChunkTiers.Bronze ? TurnMade.Key(author, chunk.Position) : null }).ToArray()),
            ["chunksLabel"] = chunks.Count > 0 ? $"└ Chunked ({chunks.Count})" : "└ Chunked",
            ["chunksText"] = missing,
            ["chunksSpinning"] = chunksSpinning
        };

    // Matched and Pulled: each parsed word with its nodes, each node with its chunks, closest first, and which words led to it, so one can be followed through.
    private static JsonObject Path(string kept, bool packed, NodeTypeBadges types)
    {
        var (path, state) = RecallPath.Read(kept, packed);
        return new JsonObject
        {
            ["state"] = state,
            ["line"] = path?.NodeLine ?? 0,
            ["matched"] = new JsonArray((path?.Words ?? []).Select(word => (JsonNode?)new JsonObject
            {
                ["word"] = word.Word,
                ["nodes"] = new JsonArray(word.Nodes.OrderByDescending(node => node.Score).Select(node => (JsonNode?)new JsonObject { ["node"] = node.Node, ["tier"] = node.Tier, ["type"] = types.Of(node.Tier, node.Node), ["score"] = Two(node.Score), ["said"] = node.Said, ["behind"] = new JsonArray((node.Behind ?? []).Select(from => (JsonNode?)JsonValue.Create(from)).ToArray()), ["silver"] = RecallPath.Json(node.Silver) }).ToArray())
            }).ToArray()),
            ["pulled"] = new JsonArray((path?.Pulled ?? []).Select(pull => (JsonNode?)new JsonObject
            {
                ["node"] = pull.Node, ["tier"] = pull.Tier, ["count"] = pull.Count,
                ["words"] = new JsonArray(path!.Words.Select((word, index) => (word, index)).Where(pair => pair.word.Nodes.Any(node => node.Node == pull.Node && node.Tier == pull.Tier))
                    .Select(pair => (JsonNode?)JsonValue.Create(pair.index)).ToArray()),
                ["chunks"] = new JsonArray(pull.Chunks.OrderByDescending(chunk => chunk.Score).Select(chunk => (JsonNode?)new JsonObject { ["words"] = chunk.Words, ["tier"] = chunk.Tier, ["score"] = Two(chunk.Score),
                    ["inPlaceOf"] = RecallPath.Json(chunk.InPlaceOf), ["leftOut"] = RecallPath.Json(chunk.LeftOut) }).ToArray())
            }).ToArray())
        };
    }

    private static int Place(RecallScoreLine line)
        => int.TryParse(line.Name.Replace("Memory ", string.Empty, StringComparison.Ordinal), out int number) ? number : 0;

    // A score line as a packed pill's why draws it: a bar its score long, a pill of what it pulled, its numbers, and the sum behind it in parts.
    private static JsonObject Score(RecallScoreLine line, IReadOnlyList<PackedMemory> memories)
    {
        var (kind, text) = Pulled(line, memories);
        var parts = RecallEquation.Parts(line.Equation);
        int scoreAt = line.Equation.LastIndexOf("= ", StringComparison.Ordinal);
        return new JsonObject
        {
            ["name"] = line.Name,
            ["share"] = Math.Clamp(line.Score, 0, 1),
            ["kind"] = kind,
            ["tier"] = kind == "transcript" ? "" : line.Tier.Length > 0 ? line.Tier : ChunkTiers.Bronze,
            ["pulled"] = text.Length <= PulledLength ? text : text[..PulledLength].TrimEnd() + "…",
            ["numbers"] = Numbers(line),
            ["matchReason"] = line.MatchReason,
            ["equation"] = line.Equation.Length == 0 ? null : new JsonObject
            {
                ["words"] = parts is { } some ? some.Words : scoreAt < 0 ? line.Equation : line.Equation[..(scoreAt + 2)],
                ["meaning"] = parts?.Meaning,
                ["formula"] = parts?.Formula.Replace("max(W, P)", "max(W, M)", StringComparison.Ordinal),
                ["score"] = parts is { } all ? all.Score : scoreAt < 0 ? "" : line.Equation[(scoreAt + 2)..],
                ["labelled"] = parts is not null
            }
        };
    }

    private static (string Kind, string Text) Pulled(RecallScoreLine line, IReadOnlyList<PackedMemory> memories)
    {
        int place = Place(line);
        if (memories.FirstOrDefault(memory => memory.Place == place) is not { } memory)
            return (line.IsStatement ? ChunkKinds.Statement : "transcript", string.Empty);
        if (memory.IsChunk && memory.Lines[0].Split(" · ", 3) is { Length: 3 } parts)
            return (parts[1], parts[2]);
        return ("transcript", memory.Rows.FirstOrDefault().Said ?? string.Empty);
    }

    private static string Numbers(RecallScoreLine line)
    {
        string words = line.WordsSum.Length > 0 ? $"words {line.WordsSum} = {Two(line.Words)}" : $"words {Two(line.Words)}";
        string meaning = $"meaning {Two(line.Meaning)}";
        if (line.Words is null && line.Meaning is not null)
            return meaning;
        return (line.Words ?? 0) >= (line.Meaning ?? 0) ? $"{words} · {meaning}" : $"{meaning} · {words}";
    }

    private static string Two(double? value) => value is double number ? number.ToString("0.00", CultureInfo.InvariantCulture) : "not kept";

    // The clock as the desktop's chart draws it: each row's steps, each stretch drawn at its own scale, the ticks of each, and each step's colour,
    // biggest step first through the chart hues.
    private static JsonObject Timeline(TurnTimeline timeline)
    {
        var colours = new Dictionary<TimelineStep, int>(ReferenceEqualityComparer.Instance);
        foreach (var (step, index) in timeline.Rows.SelectMany(row => row.Steps).OrderByDescending(step => step.Ms).Select((step, index) => (step, index)))
            colours[step] = index;
        return new JsonObject
        {
            ["start"] = Utc(timeline.Start),
            ["rows"] = new JsonArray(timeline.Rows.Select(row => (JsonNode?)new JsonObject
            {
                ["title"] = row.Title,
                ["steps"] = new JsonArray(row.Steps.Select(step => (JsonNode?)new JsonObject
                {
                    ["name"] = step.Name, ["startMs"] = step.StartMs, ["ms"] = step.Ms, ["seconds"] = TurnTimingAnalysis.Seconds(step.Ms),
                    ["color"] = "#" + ChartHues.Hue(colours[step]).ToString("X6", CultureInfo.InvariantCulture)
                }).ToArray())
            }).ToArray()),
            ["stretches"] = new JsonArray(timeline.Stretches().Select((stretch, index) =>
            {
                long length = Math.Max(1, stretch.ToMs - stretch.FromMs);
                var start = timeline.Start.AddMilliseconds(stretch.FromMs);
                var previous = index > 0 ? timeline.Stretches()[index - 1] : null;
                return (JsonNode?)new JsonObject
                {
                    ["fromMs"] = stretch.FromMs, ["toMs"] = stretch.ToMs,
                    ["cut"] = previous is null ? "" : "+" + TurnTimingAnalysis.Short(stretch.FromMs - previous.ToMs),
                    ["ticks"] = new JsonArray(TurnTimingAnalysis.TickOffsets(start, length).Select(ms => (JsonNode?)JsonValue.Create(ms)).ToArray()),
                    ["start"] = Utc(start)
                };
            }).ToArray())
        };
    }

    private static JsonArray Strings(IEnumerable<string> texts) => new(texts.Select(text => (JsonNode?)text).ToArray());

    private static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
}
