using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace maas.Data;

// refine_chunks, run by Data Factory's medallion pipeline every quarter hour: each person's new talk made into Silver, then, unless Gold is paused, their subjects with
// new Silver distilled to Gold, within a budget the call outlives. decision-the-medallion-runs-on-a-schedule-until-it-catches-up
public static class ChunkRefining
{
    public const string FunctionName = "refine_chunks";

    // Why no Gold is made on the clock; null starts it again.
    public static readonly string? GoldPaused = "paused by the owner, December 28, 2026";

    // Nobody's Silver is begun after this, so a second person's still has time to end.
    public static readonly TimeSpan SilverBudget = TimeSpan.FromSeconds(90);

    // No call at all starts after this: one model call takes up to a minute, and App Service ends a request at 230 seconds whatever the factory waits.
    public static readonly TimeSpan RunBudget = TimeSpan.FromSeconds(150);

    // How many Re-Chunk calls search the known Silver at once: each search compares with the whole of a person's Bronze, and live turns share Data Explorer.
    public const int SearchesAtOnce = 2;

    // How far behind Silver may be before a run says so as a warning.
    public static readonly TimeSpan MostBehind = TimeSpan.FromHours(1);

    // A handful of subjects a run, the owner's plan, so one run's cost is small enough to measure before the run is widened.
    public const int MostSubjectsPerRun = 5;

    // Every real person with Bronze, the one whose Bronze was read longest ago first, since the first with a backlog takes the whole of a run's Silver
    // budget. A trial's made-up people are left out: nothing reads their Silver once it is scored. decision-a-scheduled-refine-leaves-trials-people-out
    public static string PeopleQuery
        => string.Join("\n",
            $"{EveTables.Chunks} | where isnotempty(UserId) and UserId !startswith '{TrialRequests.TrialIdPrefix}' and isnotempty(Chunk) | distinct UserId",
            $"| join kind=leftouter ({EveTables.SilverChunks} | where SilverId == '{SilverMaking.MarkId}' | summarize LastRead = max(Rechunked) by UserId) on UserId",
            "| order by LastRead asc nulls first",
            "| project UserId");

    // How long the oldest turn still waiting has waited.
    public static TimeSpan Behind(DateTimeOffset now, DateTimeOffset? oldest) => oldest is { } landed && now > landed ? now - landed : TimeSpan.Zero;

    public static string BehindLine(string userId, TimeSpan behind, long turnsLeft)
        => string.Create(CultureInfo.InvariantCulture, $"{FunctionName}: Silver {Said(behind)} behind with {turnsLeft} turns left, for {userId}");

    private static string Said(TimeSpan time)
        => time.TotalHours >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(time.TotalHours)} h {time.Minutes} min") : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes} min");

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

    public static string Summary(int turnsRead, int silverWritten, int subjectsDistilled, int goldWritten, long turnsLeft)
        => string.Create(CultureInfo.InvariantCulture,
            $"Refined: {turnsRead} turns read, {silverWritten} Silver written, {(GoldPaused is null ? $"{subjectsDistilled} subjects distilled to {goldWritten} Gold" : "Gold paused")}, {turnsLeft} turns left");
}
