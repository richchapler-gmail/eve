using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// A benchmark conversation's history embedded once, as a kept user of its own, and copied by Data Explorer into each trial's user, so no run embeds
// it again and no trial recalls another's question. eve-documentation/DECISIONS.md#decision-a-benchmark-history-is-embedded-once-and-copied
public static class KeptHistory
{
    // A kept user's id starts with this, so no trial's purge, which goes by the trial's own prefix, reaches it.
    public const string UserPrefix = "kept-history-";

    // The same history gives the same kept user; any change to a session, an exchange or its words, or to what a turn is built with, gives a new
    // one, built afresh the first time an evaluation selects it, so a history kept before summaries is never asked without them.
    public static string UserIdFor(IReadOnlyList<LongMemEvalExchange> exchanges)
    {
        ArgumentNullException.ThrowIfNull(exchanges);
        return UserPrefix + LongMemEvalHistory.StableId(new[] { BuiltWith }.Concat(exchanges
            .SelectMany(exchange => new[] { exchange.SessionKey, exchange.ExchangeNumber.ToString(CultureInfo.InvariantCulture), exchange.SessionDate, exchange.Prompt, exchange.Response }))
            .ToArray());
    }

    // What a kept turn is built with; changing it makes every history build again on first use. Four lanes: raw words and summaries, 2026-12-05.
    public const string BuiltWith = "four-lanes";

    // A kept exchange's turn id, from the kept user and the exchange alone, so every trial knows it without asking.
    public static string TurnIdFor(string keptUserId, LongMemEvalExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        return LongMemEvalHistory.StableId(keptUserId, "turn", exchange.SessionKey, exchange.ExchangeNumber.ToString(CultureInfo.InvariantCulture));
    }

    public static string PreviousTurnIdFor(string keptUserId, LongMemEvalExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        return exchange.ExchangeNumber > 1
            ? LongMemEvalHistory.StableId(keptUserId, "turn", exchange.SessionKey, (exchange.ExchangeNumber - 1).ToString(CultureInfo.InvariantCulture))
            : string.Empty;
    }

    public static string ConversationIdFor(string keptUserId, LongMemEvalExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        return LongMemEvalHistory.StableId(keptUserId, "conversation", exchange.SessionKey);
    }

    public static string ExchangeIdFor(string keptUserId, LongMemEvalExchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        return LongMemEvalHistory.StableId(keptUserId, "exchange", exchange.SessionKey, exchange.ExchangeNumber.ToString(CultureInfo.InvariantCulture));
    }

    // A kept id as the trial's copy carries it, so a copied turn and the turn before it still name each other; empty stays empty.
    public static string TrialIdOf(string trialUserId, string keptId)
        => string.IsNullOrEmpty(keptId) ? string.Empty : $"{trialUserId}-{keptId}";

    // The turn ids a user holds in Transcripts, as Id, read the way the trial's purge reads ids.
    public static string LandedQuery(string userId)
        => $"{EveTables.Transcripts}\n| where {TranscriptUser.Is(KustoText.Quote(userId))}\n| summarize by Id = TranscriptId";

    // The kept user's rows written again as the trial's: every id prefixed with the trial's user, the user and its origin set, and each kept turn
    // once even if two trials wrote it. Appending to Transcripts runs its update policies, so the copy gets its own Nodes and Edges.
    public static string CopyCommand(string keptUserId, string trialUserId, TrialOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        string prefix = KustoText.Quote(trialUserId + "-");
        string user = KustoText.Quote(trialUserId);
        string test = JsonSerializer.Serialize(new
        {
            origin.TrialId,
            origin.EvaluationId,
            origin.EvaluationVersion,
            origin.StepNumber,
            origin.Attempt,
            origin.SessionId
        });
        var rewritten = new Dictionary<string, string>
        {
            ["TranscriptId"] = $"strcat({prefix}, TranscriptId)",
            ["ConversationId"] = $"strcat({prefix}, ConversationId)",
            ["ExchangeId"] = $"strcat({prefix}, ExchangeId)",
            ["Payload"] = $"bag_set_key(bag_set_key(Payload, 'UserId', {user}), 'Test', dynamic({test}))",
            ["UserId"] = user,
            ["PreviousTurnId"] = $"iff(isempty(PreviousTurnId), '', strcat({prefix}, PreviousTurnId))"
        };
        string projection = string.Join(", ", CopiedColumns.Select(column => rewritten.TryGetValue(column, out string? value) ? $"{column} = {value}" : column));
        return $".set-or-append {EveTables.Transcripts} <|\n" +
               $"{EveTables.Transcripts}\n" +
               $"| where {TranscriptUser.Is(KustoText.Quote(keptUserId))}\n" +
               "| summarize arg_max(Timestamp, *) by TranscriptId\n" +
               $"| project {projection}";
    }

    // The columns the copy writes, in its order; it must be Transcripts' own, or the append lands words in the wrong columns.
    public static readonly IReadOnlyList<string> CopiedColumns =
        ["TranscriptId", "Timestamp", "ConversationId", "ExchangeId", "Role", "Prompt", "PromptEmbedding", "PackedPrompt", "Response", "ResponseEmbedding", "PackerVersion", "Payload", "UserId", "PreviousTurnId", "Answered",
         "PromptSummary", "PromptSummaryEmbedding", "ResponseSummary", "ResponseSummaryEmbedding"];
}
