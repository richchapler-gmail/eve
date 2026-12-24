using System;
using System.Globalization;

namespace maas.Data;

// refine_chunks, run by Data Factory's medallion pipeline every quarter hour: each person's Bronze rechunked to Silver in turn order, then their subjects with
// new Silver distilled to Gold, within a budget the call outlives. decision-the-medallion-runs-on-a-schedule-until-it-catches-up
public static class ChunkRefining
{
    public const string FunctionName = "refine_chunks";

    // No rechunk call starts after this, so distilling keeps its share of the run.
    public static readonly TimeSpan RechunkBudget = TimeSpan.FromSeconds(90);

    // No call at all starts after this: one model call takes up to a minute, and App Service ends a request at 230 seconds whatever the factory waits.
    public static readonly TimeSpan RunBudget = TimeSpan.FromSeconds(150);

    // A handful of subjects a run, the owner's plan, so one run's cost is small enough to measure before the run is widened.
    public const int MostSubjectsPerRun = 5;

    // How often a run asks whether the read-through mark its last Re-Chunk call wrote has landed.
    public static readonly TimeSpan MarkPoll = TimeSpan.FromSeconds(5);

    // The person's read-through mark, where Re-Chunk's next call starts reading.
    public static string ReadThroughQuery(string userId)
        => $"{EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId == '{ChunkRechunking.ReadThroughId}' | summarize Since = max(ValidFrom)";

    // Everyone with Bronze, since a run asked for no one refines every person's memory: people before a trial's made-up ones, and among each the one
    // whose Bronze was read longest ago first, since the first with a backlog takes the whole of a run's Re-Chunk budget.
    public static string PeopleQuery
        => string.Join("\n",
            $"{EveTables.Chunks} | where isnotempty(UserId) and isnotempty(Chunk) | distinct UserId",
            $"| join kind=leftouter ({EveTables.SilverChunks} | where SilverId == '{ChunkRechunking.ReadThroughId}' | summarize LastRead = max(Rechunked) by UserId) on UserId",
            $"| extend MadeUp = iff(UserId startswith '{TrialRequests.TrialIdPrefix}', 1, 0)",
            "| order by MadeUp asc, LastRead asc nulls first",
            "| project UserId");

    // The person's Bronze chunks not yet read by Re-Chunk, counted as BronzeQuery reads them, so each run says how much backlog is left.
    public static string BronzeLeftQuery(string userId)
        => string.Join("\n",
            $"let Since = coalesce(toscalar({EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId == '{ChunkRechunking.ReadThroughId}' | summarize max(ValidFrom)), datetime(1900-01-01));",
            $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) | extend Written = ingestion_time()",
            "| summarize arg_max(Written, Created) by TranscriptId, Author, Position",
            "| where Created > Since",
            "| count");

    // Whether another call may start once this much of the run has gone.
    public static bool MayStart(TimeSpan elapsed, TimeSpan budget) => elapsed < budget;

    public static string Summary(int rechunkCalls, int bronzeRead, int silverWritten, int subjectsDistilled, int goldWritten, long bronzeLeft)
        => string.Create(CultureInfo.InvariantCulture,
            $"Refined: {bronzeRead} Bronze read in {rechunkCalls} Re-Chunk calls, {silverWritten} Silver written, {subjectsDistilled} subjects distilled to {goldWritten} Gold, {(bronzeLeft < 0 ? "Bronze left not counted" : bronzeLeft + " Bronze left")}");
}
