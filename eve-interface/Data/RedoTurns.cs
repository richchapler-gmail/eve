using System;
using System.Globalization;

namespace maas.Data;

// redo_outdated_turns: the turns summarized under an older rule, found by when their chunks landed, newest first, so a nightly batch writes
// each again under the current rule and recall reads the new chunks. eve-documentation/DECISIONS.md#decision-an-old-turn-is-redone-not-edited
public static class RedoTurns
{
    public const string FunctionName = "redo_outdated_turns";

    // Paused while summaries are retired: each call pays a model to summarize again turns whose chunks recall already reads.
    // eve-documentation/DECISIONS.md#decision-the-redo-is-paused-while-summaries-are-retired
    public static readonly bool Paused = true;

    // When the current summary rule took effect; a turn whose newest summary chunk landed before it was made under an older rule.
    // Moved forward whenever the summary rule changes, so the batch redoes every turn once more.
    public static readonly DateTimeOffset RuleSince = new(2026, 12, 16, 13, 30, 0, TimeSpan.Zero);

    // The most turns one call redoes, so a call stays inside the function app's HTTP limit and a night's model cost has a ceiling.
    public const int MostPerRun = 120;

    // Turns this new may still be waiting for their first chunks, so they are left to transcribe_turn.
    public const string SettleTime = "1h";

    public static int Most(int? asked) => Math.Clamp(asked ?? MostPerRun, 1, MostPerRun);

    // A person's turns, not a benchmark's history, whose summary chunks landed before RuleSince or never, newest first.
    public static string OutdatedQuery(int most)
        => string.Join("\n",
            Outdated(),
            $"| top {Most(most)} by Timestamp desc",
            "| project TranscriptId, UserId, Timestamp, Prompt, Pasted, Response, UserDisplayName");

    // How many outdated turns are left after a call, so the job's output says whether more nights are needed.
    public static string RemainingQuery() => Outdated() + "\n| count";

    private static string Outdated()
        => string.Join("\n",
            $"let Since = datetime({RuleSince.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)});",
            $"let Landed = {EveTables.Chunks}",
            $"| where Author in (\"{TranscriptLanes.UserSummaryAuthor}\", \"{TranscriptLanes.EveSummaryAuthor}\")",
            "| summarize LastWritten = max(ingestion_time()) by TranscriptId;",
            $"{EveTables.Transcripts}",
            $"| where Role == '{TranscriptRoles.Exchange}' and Timestamp < ago({SettleTime})",
            $"| where tostring(Payload.Channel) != '{CostChannels.Automated}' and (isnotempty(Prompt) or isnotempty(Response))",
            $"| summarize arg_max(Timestamp, Prompt, Response, Payload, UserId) by TranscriptId",
            $"| extend UserId = {TranscriptUser.Id}, Pasted = tostring(Payload.Pasted), UserDisplayName = tostring(Payload.UserDisplayName)",
            "| join kind=leftouter Landed on TranscriptId",
            "| where isnull(LastWritten) or LastWritten < Since");
}
