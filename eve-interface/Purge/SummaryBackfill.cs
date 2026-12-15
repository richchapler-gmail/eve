using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;

namespace maas.Purge;

// Backfill on the Governance page: the chosen people's turns sent again through embed_turn, as each Transcript row's Summarize sends one, so a turn from
// before the summarizer's current rules gets its summaries, chunks and turn summary now. eve-documentation/DECISIONS.md#decision-backfill-is-summarize-for-many-turns
public static class SummaryBackfill
{
    // Sent this many at a time, so the summarizer is kept busy without the hub or the model being asked for hundreds at once.
    public const int TurnsAtOnce = 4;

    // About what those three calls cost together, read from Costs' summarize rows; the confirmation says "about", and Costs has the real figure after.
    public const decimal DollarsPerTurn = 0.02m;

    // How many turns a first backfill offers, so a person sees the cost of a few before sending the rest.
    public const int FirstBatch = 25;

    // About how long one turn's summarizing takes once sent, read from the Transcript page's Async row; TurnsAtOnce of them run together.
    public const int SecondsPerTurn = 20;

    // "25 turns, about $0.50 and 3 minutes", the confirmation's line for the turns chosen.
    public static string Estimate(int turns)
    {
        int minutes = Math.Max(1, (int)Math.Ceiling(turns * (double)SecondsPerTurn / TurnsAtOnce / 60));
        return $"{turns:N0} turn{(turns == 1 ? "" : "s")}, about ${turns * DollarsPerTurn:N2} and {minutes} minute{(minutes == 1 ? "" : "s")}";
    }

    // A turn is sent when it has never been restated, or, when every turn is asked for, whenever it has words to summarize.
    public static bool Needs(TranscriptExchange turn, bool everyTurn)
        => turn.Prompt.Trim().Length > 0 && (everyTurn || turn.TurnSummary.Trim().Length == 0);

    // Whether a turn belongs to the people the Governance page has chosen.
    public static bool IsWhose(string userId, PurgeWhose whose)
        => whose.IsEveryone
            || (whose.StartsWith ? userId.StartsWith(whose.UserId!, StringComparison.Ordinal)
                : whose.Except ? !string.Equals(userId, whose.UserId, StringComparison.Ordinal)
                : string.Equals(userId, whose.UserId, StringComparison.Ordinal));

    // The turns to send, oldest first, so a backfill stopped part way leaves the history filled from its start.
    public static IReadOnlyList<TranscriptExchange> Chosen(IEnumerable<TranscriptExchange> turns, PurgeWhose whose, bool everyTurn)
        => turns.Where(turn => IsWhose(turn.UserId, whose) && Needs(turn, everyTurn))
            .GroupBy(turn => turn.ExchangeId).Select(group => group.First())
            .OrderBy(turn => turn.Timestamp)
            .ToArray();

    // How many of the sent turns have their turn summary yet: rows landed since the backfill began, so an old summary does not count.
    public static string LandedQuery(IEnumerable<string> turnIds, DateTimeOffset since)
        => $"{EveTables.Chunks} | where TranscriptId in ({string.Join(", ", turnIds.Select(KustoText.Quote))})"
            + $" and Author == {KustoText.Quote(TranscriptLanes.TurnSummaryAuthor)} and ingestion_time() >= datetime({since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ})"
            + " | summarize Landed = dcount(TranscriptId)";

    // "Sent 25 of 25 | Summarized 7 of 25: elapsed 1:12s", the line under the progress bar.
    public static string Progress(int sent, int landed, int total, TimeSpan elapsed)
        => $"Sent {sent} of {total} | Summarized {landed} of {total}: elapsed {ElapsedClock(elapsed)}s";

    // The status line, as the status standard writes one: "Backfilling 23 of 312: 1 failed, elapsed 1:41s".
    public static string Status(int sent, int total, int failed, TimeSpan elapsed)
    {
        var details = new List<string>();
        if (failed > 0)
            details.Add($"{failed} failed");
        details.Add($"elapsed {ElapsedClock(elapsed)}s");
        return $"Backfilling {sent} of {total}: {string.Join(", ", details)}";
    }

    // A clock with no leading zero, hours only once there is one, as the status standard writes elapsed time.
    public static string ElapsedClock(TimeSpan elapsed)
        => elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
}
