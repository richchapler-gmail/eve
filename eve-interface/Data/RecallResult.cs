using System;
using System.Collections.Generic;

namespace maas.Data;

// What a transcript recall found and how, apart from the store that runs it so the transcript arm's composition links without a network.
public sealed record RecallEvidence(
    IReadOnlyList<string> Cues,
    string Kql,
    int ResultCount,
    IReadOnlyList<RecallSource> Sources)
{
    public static RecallEvidence Skipped(IReadOnlyList<string> cues, string reason)
        => new(cues, string.Empty, 0, []) { SkippedReason = reason };

    // Set when no query ran, so "I don't know" is distinguishable from "found nothing".
    public string? SkippedReason { get; private init; }
}

public sealed record RecallSource(string ConversationId, string TurnId, string Role, double Score);


public sealed record RecallResult(IReadOnlyList<RecalledTurn> Turns, RecallEvidence Evidence);

public sealed record RecalledTurn(
    DateTimeOffset Timestamp,
    string ConversationId,
    string ExchangeId,
    string TurnId,
    string Role,
    string Text,
    string UserDisplayName,
    string PromptInterpretationKey,
    double Score);
