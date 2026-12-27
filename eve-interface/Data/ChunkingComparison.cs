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
    public const string WordingField = "wording";
    public const int DefaultTurns = 5;
    public const int MostTurns = 10;
    // Calls in flight at once, so ten turns on three models finish inside the gateway's wait without a burst the API refuses.
    public const int MostCallsAtOnce = 6;

    public sealed record Variant(string Name, string Model, string Thinking, ChunkWording Wording = ChunkWording.Live);

    // Haiku with thinking off, Haiku at its lowest effort as live turns run it, and Sonnet 5.6, which always thinks, at its lowest effort.
    public static readonly IReadOnlyList<Variant> Variants =
    [
        new("Haiku 5.5, thinking off", TurnSummary.SummarizeModel, ModelThinking.Off),
        new("Haiku 5.5, low effort", TurnSummary.SummarizeModel, ModelThinking.Low),
        new("Sonnet 5.6, low effort", "claude-sonnet-5-6", ModelThinking.Low),
    ];

    // The words in force beside the words proposed, each on the model live turns run, so a change to the words is measured before it is live.
    public static readonly IReadOnlyList<Variant> Wordings =
    [
        new("Words in force", TurnSummary.SummarizeModel, ModelThinking.Low),
        new("Words proposed", TurnSummary.SummarizeModel, ModelThinking.Low, ChunkWording.Proposed),
    ];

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

    // Each question the live turn is asked, with the exchanges read before it, both sides; its restatement too when the words are what is compared.
    public static IReadOnlyList<ChunkQuestion> Questions(Turn turn, string person, IReadOnlyList<ChunkRechunking.PriorTurn> before, ChunkWording wording = ChunkWording.Live, bool restated = false)
    {
        var asked = new ChunkQuestions.Turn(person, TranscriptPlaceholders.Prompt(turn.Prompt, turn.Pasted), turn.Response, before);
        var questions = ChunkQuestions.OfPerson(asked, wording).Concat(ChunkQuestions.OfAnswer(asked, wording));
        return (restated && ChunkQuestions.Restatement(asked, wording) is { } whole ? questions.Append(whole) : questions).ToArray();
    }

    // A restatement is one line with no kind of its own, so it is given its kind before it is counted with the chunks.
    public static string Reply(ChunkQuestion question, string reply)
        => question.Instruction is not (TurnSummary.RestateInstruction or ChunkQuestions.RestateInstruction) ? reply
            : TurnSummary.Restatement(reply) is { Length: > 0 } line ? $"{ChunkKinds.Summary}: {line}" : TurnSummary.NoFacts;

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
