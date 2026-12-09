using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

namespace maas.Providers;

// The transcript arm's recall: the cue-scored transcript search seeded by Enrich's interpretation, with every exit explained.
// run_turn's transcript memory type: eve-documentation/DECISIONS.md#decision-run-turn-is-the-shared-turn
public static class RecallTranscriptTurns
{
    public delegate Task<RecallResult> RecallTurns(IEnumerable<string> cues, string currentConversationId, string userId, int maxResults, CancellationToken cancellationToken);

    public const int MaxResults = 5;

    public static async Task<RecallResult> BestEffortAsync(
        RecallTurns? recall,
        PromptInterpretation? interpretation,
        string conversationId,
        string userId,
        AppLog? log = null,
        CancellationToken cancellationToken = default)
    {
        if (interpretation == null)
        {
            log?.Error("Memory recall skipped: prompt interpretation was unavailable");
            return new RecallResult([], RecallEvidence.Skipped([], "interpretation unavailable"));
        }

        if (recall == null)
        {
            log?.Error("Memory recall skipped: Data Explorer transcript history is not configured");
            return new RecallResult([], RecallEvidence.Skipped([], "history store not configured"));
        }

        // Recall reads only the asking user's turns: eve-documentation/DECISIONS.md#decision-memory-is-recalled-by-user
        if (string.IsNullOrWhiteSpace(userId))
        {
            log?.Error("Memory recall skipped: no user was named");
            return new RecallResult([], RecallEvidence.Skipped([], "no user was named"));
        }

        var cues = interpretation.GetRecallCues();
        if (cues.Count == 0)
        {
            log?.Error("Memory recall skipped: interpretation produced no search cues");
            return new RecallResult([], RecallEvidence.Skipped([], "interpretation produced no cues"));
        }

        try
        {
            log?.Info($"Recall cues: {string.Join(", ", cues)}");
            var result = await recall(cues, conversationId ?? string.Empty, userId.Trim(), MaxResults, cancellationToken).ConfigureAwait(false);
            log?.Info("Recall KQL: " + result.Evidence.Kql.ReplaceLineEndings(" "));
            log?.Info($"Recalled {result.Turns.Count} distinct turn(s) from Data Explorer");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Error("Memory recall failed: " + ex.Message);
            return new RecallResult([], RecallEvidence.Skipped(cues, "query failed: " + ex.Message));
        }
    }
}
