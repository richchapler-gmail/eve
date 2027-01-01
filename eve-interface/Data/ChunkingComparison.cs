using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// compare_chunking_models: the person's own recent turns chunked again by each model and thinking setting worth comparing, as a live turn is
// chunked, the replies counted and priced and nothing written to Chunks, so which model chunks best for its cost is read from one table.
public static class ChunkingComparison
{
    public const string FunctionName = "compare_chunking_models";
    public const string Caller = "compare-chunking";
    public const string TurnsField = "turns";
    public const string TranscriptIdsField = "transcriptIds";
    public const string OwnWordsBeforeField = "ownWordsBefore";
    public const string ModelsField = "models";
    // What the models field may say: the live turn's own model alone, or every one worth comparing.
    public const string LiveModel = "Live";
    public const string AllModels = "All";
    public const int DefaultTurns = 5;
    public const int MostTurns = 10;
    // Calls in flight at once, so ten turns on three models finish inside the gateway's wait without a burst the API refuses.
    public const int MostCallsAtOnce = 6;

    public sealed record Variant(string Name, string Model, string Thinking);

    // A small model with thinking off, the same at its lowest effort as live turns run it, and a medium one at its lowest effort; each is named with the
    // model behind it, since what is compared is a real model and a size's may change.
    public static IReadOnlyList<Variant> Variants(ModelCatalog catalog)
    {
        Variant Of(string size, string thinking, string said)
            => catalog.OfSize(size) is { } sized ? new($"{size}, {sized.DisplayName}, {said}", sized.Model, thinking) : throw new InvalidOperationException($"No model is behind the size {size}.");
        return [Of(ModelSizes.Small, ModelThinking.Off, "thinking off"), Of(ModelSizes.Small, ModelThinking.Low, "low effort"), Of(ModelSizes.Medium, ModelThinking.Low, "low effort")];
    }

    // The live turn's own, by the model Real-Time Chunk is set to run now, which may be none of the ones compared.
    public static Variant Live(ModelCatalog catalog, string model)
        => Variants(catalog).FirstOrDefault(variant => variant.Model == model && variant.Thinking == ModelThinking.Low)
            ?? new($"{(catalog.SizeOf(model) is { } size && catalog.OfSize(size) is { } sized && sized.Model == model ? $"{size}, {sized.DisplayName}" : model)}, low effort", model, ModelThinking.Low);

    // Whether every model is asked: as the field says, or, left out, only when nothing but the models is being compared, since the bigger one is nearly all a try's cost. Null when the field says neither.
    public static bool? AsksAll(string? models, bool tryingAChange)
        => string.IsNullOrWhiteSpace(models) ? !tryingAChange
            : string.Equals(models.Trim(), AllModels, StringComparison.OrdinalIgnoreCase) ? true
            : string.Equals(models.Trim(), LiveModel, StringComparison.OrdinalIgnoreCase) ? false : null;

    // What a comparison spent and what the day's came to with it, in figures and in one line; a call on a model with no price must never read as free.
    public static (decimal? Day, string Says) Spent(decimal? spent, decimal? earlierInDay)
    {
        decimal? day = spent + earlierInDay;
        return (day, $"It spent {(spent is { } own ? CostMoney.Format(own) : "an unknown price")}, and comparisons have spent {(day is { } total ? CostMoney.Format(total) : "an unknown price")} since midnight UTC, without any from the last few minutes");
    }

    public sealed record Turn(string TranscriptId, DateTime Said, string Person, string Prompt, string Pasted, string Response, string ConversationId = "");

    public static int TurnsAsked(int? asked) => Math.Clamp(asked is > 0 ? asked.Value : DefaultTurns, 1, MostTurns);

    // The person's newest exchanges, or the ones named.
    public static string TurnsQuery(string userId, int turns, IReadOnlyList<string> transcriptIds)
        => string.Join("\n",
            $"{EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))} and isnotempty(Prompt)",
            transcriptIds.Count > 0
                ? $"| where TranscriptId in ({string.Join(", ", transcriptIds.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))})"
                : string.Empty,
            "| extend Person = tostring(Payload.UserDisplayName), Pasted = tostring(Payload.Pasted)",
            "| summarize arg_min(Timestamp, TranscriptId, Prompt, Pasted, Response, Person, ConversationId) by ExchangeId",
            $"| top {(transcriptIds.Count > 0 ? MostTurns : turns).ToString(CultureInfo.InvariantCulture)} by Timestamp desc",
            "| project TranscriptId, Timestamp, Person, Prompt, Pasted, Response, ConversationId");

    // Each question the live turn is asked, with the exchanges read before it, both sides.
    public static IReadOnlyList<ChunkQuestion> Questions(Turn turn, string person, IReadOnlyList<ChunkRechunking.PriorTurn> before, string? instruction = null, int? ownWordsBefore = null)
    {
        var asked = new ChunkQuestions.Turn(person, TranscriptPlaceholders.Prompt(turn.Prompt, turn.Pasted), turn.Response, before) 
        {
            Instruction = instruction ?? TurnSummary.Instruction, OwnWordsBefore = Math.Clamp(ownWordsBefore ?? ChunkQuestions.MostOwnWordsBefore, 0, ChunkRechunking.MostCharactersPerTurn),
        };
        return ChunkQuestions.OfPerson(asked).Concat(ChunkQuestions.OfAnswer(asked)).ToArray();
    }

    // One model's replies to one turn's pieces: its chunks with their kinds, how many pieces it answered NONE, the first failure and its tokens.
    public sealed record Outcome(IReadOnlyList<ChunkLine> Chunks, int NoneAnswers, string Error, long InputTokens, long OutputTokens, long Milliseconds);

    public static Outcome Tally(IEnumerable<(string Reply, string Error, long InputTokens, long OutputTokens)> replies, long milliseconds)
    {
        var chunks = new List<ChunkLine>();
        int none = 0;
        string error = string.Empty;
        long input = 0, output = 0;
        foreach (var reply in replies)
        {
            input += reply.InputTokens;
            output += reply.OutputTokens;
            if (reply.Error.Length > 0)
            {
                if (error.Length == 0)
                    error = reply.Error;
                continue;
            }
            if (TurnSummary.Clean(reply.Reply).Length == 0)
                none++;
            else
                chunks.AddRange(Chunks.Lines(reply.Reply));
        }
        return new Outcome(chunks, none, error, input, output, milliseconds);
    }

    // What the tokens cost at the rate in force, or null when the model has no rate, which must never read as free.
    public static decimal? Cost(CostRateTable rates, string model, DateTimeOffset when, long inputTokens, long outputTokens)
        => rates.Resolve(model, when)?.Price((int)Math.Min(inputTokens, int.MaxValue), 0, 0, (int)Math.Min(outputTokens, int.MaxValue));
}
