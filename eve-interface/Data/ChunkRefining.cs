using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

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

    // How many Re-Chunk calls one read is asked in, side by side. One at a time read about 60 chunks a run, no more than a day of talk adds, so a backlog
    // of three days never shrank. decision-refine-reads-ten-batches-side-by-side
    public const int BatchesPerRead = 10;

    // How many of them search the known Silver at once: each search compares with the whole of a person's Bronze, and live turns share Data Explorer.
    public const int SearchesAtOnce = 2;

    // How far behind Silver or Gold may be before a run says so as a warning.
    public static readonly TimeSpan MostBehind = TimeSpan.FromHours(1);

    // A handful of subjects a run, the owner's plan, so one run's cost is small enough to measure before the run is widened.
    public const int MostSubjectsPerRun = 5;

    // How often a run asks whether the read-through mark its last Re-Chunk call wrote has landed.
    public static readonly TimeSpan MarkPoll = TimeSpan.FromSeconds(5);

    // The person's read-through mark, where Re-Chunk's next call starts reading.
    public static string ReadThroughQuery(string userId)
        => $"{EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId == '{ChunkRechunking.ReadThroughId}' | summarize Since = max(ValidFrom)";

    // Every real person with Bronze, the one whose Bronze was read longest ago first, since the first with a backlog takes the whole of a run's Re-Chunk
    // budget. A trial's made-up people are left out: nothing reads their Silver once it is scored. decision-a-scheduled-refine-leaves-trials-people-out
    public static string PeopleQuery
        => string.Join("\n",
            $"{EveTables.Chunks} | where isnotempty(UserId) and UserId !startswith '{TrialRequests.TrialIdPrefix}' and isnotempty(Chunk) | distinct UserId",
            $"| join kind=leftouter ({EveTables.SilverChunks} | where SilverId == '{ChunkRechunking.ReadThroughId}' | summarize LastRead = max(Rechunked) by UserId) on UserId",
            "| order by LastRead asc nulls first",
            "| project UserId");

    // The person's Bronze chunks not yet read by Re-Chunk, counted as BronzeQuery reads them, with when the oldest was said, the newest of all their Bronze, and
    // the newest turn their Gold stands on, so each run says how much is left and how far behind each tier is.
    public static string BehindQuery(string userId)
        => string.Join("\n",
            $"let Since = coalesce(toscalar({EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId == '{ChunkRechunking.ReadThroughId}' | summarize max(ValidFrom)), datetime(1900-01-01));",
            $"let GoldSaid = toscalar({EveTables.GoldChunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) | summarize max(LastSaid));",
            $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) and not({Chunks.TalksToItself("Chunk")}) | extend Written = ingestion_time()",
            "| summarize arg_max(Written, Created, Kind) by TranscriptId, Author, Position",
            $"| where Kind != {KustoText.Quote(ChunkKinds.Joke)}",
            "| extend Unread = Created > Since",
            "| summarize Count = countif(Unread), Oldest = minif(Created, Unread), Newest = max(Created)",
            "| extend GoldThrough = GoldSaid");

    // The count of them alone, which a try waits on before it asks a test copy to learn.
    public static string BronzeLeftQuery(string userId) => BehindQuery(userId) + "\n| project Count";

    // How far behind a person's Silver and Gold are: Silver by its oldest unread chunk, Gold by how much newer their newest chunk is than the newest turn Gold
    // stands on. Gold is judged only while they are talking, since a quiet night leaves nothing new to distill.
    public static (TimeSpan Silver, TimeSpan Gold) Behind(DateTimeOffset now, DateTimeOffset? oldest, DateTimeOffset? newest, DateTimeOffset? goldThrough)
    {
        static TimeSpan Since(DateTimeOffset later, DateTimeOffset earlier) => later > earlier ? later - earlier : TimeSpan.Zero;
        return (oldest is { } unread ? Since(now, unread) : TimeSpan.Zero,
            newest is { } said && goldThrough is { } gold && Since(now, said) <= MostBehind ? Since(said, gold) : TimeSpan.Zero);
    }

    public static bool TooFarBehind((TimeSpan Silver, TimeSpan Gold) behind) => behind.Silver > MostBehind || behind.Gold > MostBehind;

    public static string BehindLine(string userId, (TimeSpan Silver, TimeSpan Gold) behind, long bronzeLeft)
        => string.Create(CultureInfo.InvariantCulture, $"{FunctionName}: Silver {Said(behind.Silver)} behind with {bronzeLeft} Bronze left, Gold {Said(behind.Gold)} behind, for {userId}");

    private static string Said(TimeSpan time)
        => time.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(time.TotalHours)} h {time.Minutes} min") : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes} min");

    // How much of an hour's Bronze may be called misread before it is a failure, in a hundred, and the fewest chunks an hour is judged on, so a small run
    // never is. The morning true memories were set aside read 16 in a hundred; no hour since passed 5. decision-too-many-misread-in-an-hour-is-an-error
    public const int MostMisreadInAHundred = 10;
    public const int FewestChunksJudged = 100;

    // The person's Bronze chunks Re-Chunk answered for in the last hour, each once, and how many of them it called misread. Silver a later call ended
    // names chunks that call did not read, so it is left out.
    public static string MisreadLastHourQuery(string userId)
        => string.Join("\n",
            $"union ({EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and Rechunked > ago(1h) and SilverId !startswith '{ChunkRechunking.ReadThroughPrefix}' and coalesce(IsCurrent, true) | project BronzeKeys, IsMisread = false),",
            $"  ({EveTables.SilverQuarantine} | where UserId == {KustoText.Quote(userId)} and Rechunked > ago(1h) and Reason != {KustoText.Quote(ChunkRechunking.BorneOut)} | project BronzeKeys, IsMisread = Reason == {KustoText.Quote(ChunkRechunking.Misread)})",
            "| mv-expand Key = BronzeKeys to typeof(string)",
            "| summarize IsMisread = max(toint(IsMisread)) by Key",
            "| summarize Answered = toint(count()), Misread = toint(sum(IsMisread))");

    // What Logs says when too much of an hour's Bronze was called misread, or null when it was not.
    public static string? TooManySetAside(string userId, int misread, int answered)
        => answered >= FewestChunksJudged && misread * 100 > answered * MostMisreadInAHundred
            ? string.Create(CultureInfo.InvariantCulture, $"{FunctionName}: too many memories set aside as misread, {misread} of {answered} in the last hour, for {userId}")
            : null;

    public const string SkippedPrefix = "Skipped: ";

    public static string Skipped(string clusterState) => $"{SkippedPrefix}Data Explorer was {clusterState}, so the next run reads on from here";

    // A run the nightly stop catches is skipped and says so, since the next quarter hour's reads on from the same mark; any other failure is one.
    public static async Task<JsonNode?> SkipWhenStoppedAsync(Func<Task<JsonNode?>> refine, Func<Task<string?>> clusterState, Action<string> log)
    {
        try
        {
            return await refine().ConfigureAwait(false);
        }
        catch (Exception failure) when (ErrorTriage.DataExplorerNotAnswering(failure))
        {
            if (await clusterState().ConfigureAwait(false) is not { } state || !maas.Diagnostics.DataExplorerStoppedFailure.IsStopState(state))
                throw;
            log($"{FunctionName}: {Skipped(state)}");
            return new JsonObject { ["people"] = new JsonArray(), ["message"] = Skipped(state) };
        }
    }

    // Whether another call may start once this much of the run has gone.
    public static bool MayStart(TimeSpan elapsed, TimeSpan budget) => elapsed < budget;

    public static string Summary(int rechunkCalls, int bronzeRead, int silverWritten, int subjectsDistilled, int goldWritten, long bronzeLeft)
        => string.Create(CultureInfo.InvariantCulture,
            $"Refined: {bronzeRead} Bronze read in {rechunkCalls} Re-Chunk calls, {silverWritten} Silver written, {subjectsDistilled} subjects distilled to {goldWritten} Gold, {(bronzeLeft < 0 ? "Bronze left not counted" : bronzeLeft + " Bronze left")}");
}
