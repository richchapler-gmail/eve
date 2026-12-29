using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace maas.Data;

// One run of a scheduled job: its pipeline by name, when it started, when it ended if it succeeded, whether a schedule started it, its id and whether it is
// at work now.
public sealed record JobRun(string Pipeline, DateTimeOffset Start, DateTimeOffset? End, bool Scheduled = false, string RunId = "", bool Running = false);

// The jobs that ran and left no line in Logs, and those that never started. Every function writes a line as it answers, so a missing one means Logs may be losing failures too,
// and an empty Logs page is no longer good news. decision-a-job-that-leaves-no-line-counts-as-an-error
public static class QuietJobs
{
    // The five-minute clock's pipeline, by its suffix; a job it starts was started by a schedule as surely as one with a trigger of its own.
    public const string Clock = "pipeline_wake";

    // Longer than any job may take: its calls end within ten minutes, so one older than this is stuck.
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(20);

    // The first thing a job does: the earlier run of its own pipeline still at work, or null when it may go on. A run started by hand names none and goes on.
    // decision-one-clock-for-each-interval-and-every-job-looks-first
    public static JobRun? StillRunning(IReadOnlyList<JobRun> runs, string ownRunId)
        => runs.FirstOrDefault(run => ownRunId.Length > 0 && run.RunId == ownRunId) is { } own
            ? runs.Where(run => run.Running && run.Pipeline == own.Pipeline && run.RunId != own.RunId && run.Start < own.Start).OrderBy(run => run.Start).FirstOrDefault()
            : null;

    public static bool Overstayed(JobRun earlier, DateTimeOffset now) => now - earlier.Start > Longest;

    public static string Stopped(JobRun earlier) => $"{earlier.Pipeline} is still running since {Iso(earlier.Start)}, so this run stopped";

    // The words an overstayed one opens with, one cause however often it is met.
    public const string Stuck = "a job has run past its longest time and may be stuck";

    // How every function's line of success reads: its name, these words, its milliseconds.
    public const string AnsweredWords = " answered in ";

    // Each quarter hour's pipeline, by the suffix it takes after the instance's prefix, with the function whose line its run leaves.
    public static IReadOnlyList<(string Pipeline, string Function)> Jobs { get; } =
    [
        (Clock, "run_waiting_jobs"),
        ("pipeline_errors", ErrorTriage.FunctionName),
        ("pipeline_medallion", ChunkRefining.FunctionName),
    ];

    // A line travels by the Event Hub, and waits there while Data Explorer is stopped, so a run is judged only this long after it ended or the stop did.
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(20);

    // A new eve's schedules start within a quarter hour of each other, so none is missed until one has run this long.
    private static readonly TimeSpan SchedulesSettled = TimeSpan.FromHours(1);

    // The two clocks, the factory's and the function app's, may differ by this much.
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    // A deploy writes its verdict as it ends and replaces the workers in the minutes before it, which may lose a line that was being sent.
    private static readonly TimeSpan BeforeVerdict = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AfterVerdict = TimeSpan.FromMinutes(5);

    public const string LogsType = "logs";
    public const string WroteNothing = "a job ran and wrote nothing";
    public const string WroteNothingInAnUpdate = "a job ran during an update and wrote nothing";
    public const string CutOff = "a job was cut off before it answered";
    public const string NeverStarted = "a job due every quarter hour has not started";
    public const string NotRead = "the runs of the scheduled jobs could not be read, so a silent one would be missed";

    public static string AnsweredLine(string function) => function + AnsweredWords;

    // How a call its caller left reads after its name: it ran and did not finish, which is neither an answer nor silence.
    public static string CutOffLine(string function) => function + " stopped after ";

    // How every function's line of failure reads after its name. Data Factory calls such a run succeeded, since the function did answer it.
    public const string FailedWord = "failed";

    private static string FailedLine(string function) => $"{function} {FailedWord}: ";

    // Every run of the quarter hour's pipelines, however it ended, since one that failed did start, as Data Factory's queryPipelineRuns takes it.
    public static JsonObject RunsBody(string prefix, DateTimeOffset now) => new()
    {
        ["lastUpdatedAfter"] = Iso(now - ErrorTriage.Window),
        ["lastUpdatedBefore"] = Iso(now),
        ["filters"] = new JsonArray(
            new JsonObject { ["operand"] = "PipelineName", ["operator"] = "In", ["values"] = new JsonArray(Jobs.Select(job => (JsonNode?)(prefix + job.Pipeline)).ToArray()) }),
    };

    public static IReadOnlyList<JobRun> ReadRuns(JsonNode? answer)
        => (answer?["value"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(run => run["pipelineName"] is not null && Time(run["runStart"]) is not null)
            .Select(run => new JobRun(run["pipelineName"]!.ToString(), Time(run["runStart"])!.Value,
                run["status"]?.ToString() == "Succeeded" ? Time(run["runEnd"]) : null,
                StartedByASchedule(run["invokedBy"] as JsonObject), run["runId"]?.ToString() ?? "", run["status"]?.ToString() == "InProgress"))
            .ToList();

    private static bool StartedByASchedule(JsonObject? by)
        => by?["invokedByType"]?.ToString() == "ScheduleTrigger" || by?["pipelineName"]?.ToString().EndsWith(Clock, StringComparison.Ordinal) == true;

    // Three ticks and more: a deploy that rewrites the clock's trigger, or a slow start, passes inside it.
    public static readonly TimeSpan MostBetweenTicks = TimeSpan.FromMinutes(30);

    public const string ClockStopped = "the one clock that starts every small job stopped";

    // The two hours' runs, and when their first tick comes late or never, the last tick before it: it dates a stop that began earlier, and an eve with none in
    // three days runs no schedule, as a test copy does. The caller asks Data Factory's queryPipelineRuns and gives its answer, or why there is none.
    public static async Task<(IReadOnlyList<JobRun> Runs, string? Error)> ReadRunsAsync(
        Func<JsonObject, Task<(JsonNode? Answer, string? Error)>> ask, string prefix, DateTimeOffset now)
    {
        var (answer, error) = await ask(RunsBody(prefix, now)).ConfigureAwait(false);
        var runs = ReadRuns(answer);
        var first = Ticks(runs).Select(tick => tick.Start).FirstOrDefault(now);
        if (error is not null || first <= now - ErrorTriage.Window + MostBetweenTicks)
            return (runs, error);

        (answer, error) = await ask(NightlyRuns.QueryRunsBody(prefix + Clock, now)).ConfigureAwait(false);
        return Ticks(ReadRuns(answer)).LastOrDefault(tick => tick.Start < first) is { } before
            ? ([.. runs, before with { Running = false }], error)
            : (runs, error);
    }

    private static List<JobRun> Ticks(IEnumerable<JobRun> runs)
        => runs.Where(run => run.Scheduled && run.Pipeline.EndsWith(Clock, StringComparison.Ordinal)).OrderBy(run => run.Start).ToList();

    public static bool HasTicked(IReadOnlyList<JobRun> runs) => Ticks(runs).Count > 0;

    // Whether the clock stands still now; one that ticks again says its own gap, from the errors job it starts.
    public static bool ClockStands(IReadOnlyList<JobRun> runs, DateTimeOffset now)
        => Ticks(runs) is [.., var last] && now - last.Start > MostBetweenTicks;

    // One error row for each time the clock stood still, mended since or not, dated to the last tick before it so it counts once however often it is seen.
    public static IReadOnlyList<ErrorRow> Stops(IReadOnlyList<JobRun> runs, DateTimeOffset now)
    {
        var ticks = Ticks(runs);
        return ticks.Select((tick, index) => (Tick: tick, Next: index + 1 < ticks.Count ? ticks[index + 1].Start : (DateTimeOffset?)null))
            .Where(pair => (pair.Next ?? now) - pair.Tick.Start > MostBetweenTicks)
            .Select(pair => new ErrorRow(pair.Tick.Start, LogsType, pair.Tick.Pipeline,
                $"{ClockStopped}\nlast tick {Iso(pair.Tick.Start)}, {(pair.Next is { } next ? $"next {Iso(next)}" : "none since")}"))
            .ToList();
    }

    // Each job's lines, and the verdict each deploy of an instance writes.
    public static string LinesQuery(DateTimeOffset now)
        => string.Join("\n",
            $"{EveTables.Logs}",
            $"| where Timestamp > {KustoText.Time(now - ErrorTriage.Window - Slack)}",
            $"| where {string.Join(" or ", Jobs.Select(job => $"Message contains {KustoText.Quote(AnsweredLine(job.Function))} or Message startswith {KustoText.Quote(CutOffLine(job.Function))}"))} or Message startswith {KustoText.Quote(DeployVerdict)}",
            "| project Timestamp, Type, Source, Message",
            "| order by Timestamp desc",
            $"| take {ErrorTriage.MostRows}");

    private const string DeployVerdict = "Deploy of ";

    // One error row for each run whose function left no line inside it, that it answered or that it failed, dated to the run's end; a run a deploy overlapped is a cause of its own,
    // since a worker being replaced may lose its last lines, and so is one cut off before it answered, unless the nightly stop did it.
    public static IReadOnlyList<ErrorRow> Silent(IReadOnlyList<JobRun> runs, IReadOnlyList<ErrorRow> lines, IReadOnlyList<ErrorRow> errors, DateTimeOffset now)
    {
        var stops = errors.Where(ErrorTriage.MetTheStop).Select(row => row.Timestamp).ToList();
        var stopped = stops.DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return (from ran in runs
                where ran.End is not null
                let run = (ran.Pipeline, ran.Start, End: ran.End!.Value)
                let job = Jobs.FirstOrDefault(job => run.Pipeline.EndsWith(job.Pipeline, StringComparison.Ordinal))
                where job.Function is not null
                where run.End > now - ErrorTriage.Window && Later(run.End, stopped) <= now - Settle
                where !lines.Where(line => line.Message.Contains(AnsweredLine(job.Function), StringComparison.Ordinal))
                    .Concat(errors.Where(row => row.Message.StartsWith(FailedLine(job.Function), StringComparison.Ordinal)))
                    .Any(line => line.Timestamp >= run.Start - Slack && line.Timestamp <= run.End + Slack)
                let cutOff = lines.Any(line => line.Message.StartsWith(CutOffLine(job.Function), StringComparison.Ordinal)
                                               && line.Timestamp >= run.Start - Slack && line.Timestamp <= run.End + Slack)
                where !cutOff || !stops.Any(stop => (stop - run.End).Duration() <= ErrorTriage.StopReach)
                let instance = run.Pipeline[..^job.Pipeline.Length]
                let updating = lines.Any(line => line.Message.StartsWith($"{DeployVerdict}{instance}:", StringComparison.Ordinal)
                                                 && line.Timestamp - BeforeVerdict <= run.End && line.Timestamp + AfterVerdict >= run.Start)
                orderby run.End
                select new ErrorRow(run.End, LogsType, run.Pipeline, cutOff ? CutOff : updating ? WroteNothingInAnUpdate : WroteNothing))
            .ToList();
    }

    // One error row for each job its schedule did not start in the window. The other jobs' schedules say whether this eve runs any, since the test copy
    // runs none and a deploy's own runs are no schedule's, and one the owner paused is not missed. Dated to the window's own two hours, so a job that stays stopped is counted once in each.
    public static IReadOnlyList<ErrorRow> Unstarted(IReadOnlyList<JobRun> runs, DateTimeOffset now, Func<string, string?>? paused = null)
    {
        var scheduled = runs.Where(run => run.Scheduled && run.Start > now - ErrorTriage.Window).ToList();
        // A clock that stood still started none of them, and is one cause and not three.
        if (scheduled.Count == 0 || scheduled.Min(run => run.Start) > now - SchedulesSettled || Stops(runs, now).Count > 0)
            return [];
        string prefix = (from run in scheduled
                         from job in Jobs
                         where run.Pipeline.EndsWith(job.Pipeline, StringComparison.Ordinal)
                         select run.Pipeline[..^job.Pipeline.Length]).First();
        var at = new DateTimeOffset(now.UtcTicks - now.UtcTicks % ErrorTriage.Window.Ticks, TimeSpan.Zero);
        return Jobs.Select(job => prefix + job.Pipeline)
            .Where(pipeline => (paused ?? NightlyRuns.Paused)(pipeline) is null && scheduled.All(run => run.Pipeline != pipeline))
            .Select(pipeline => new ErrorRow(at, LogsType, pipeline, NeverStarted))
            .ToList();
    }

    private static DateTimeOffset Later(DateTimeOffset one, DateTimeOffset other) => one > other ? one : other;

    private static string Iso(DateTimeOffset when) => when.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Time(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;
}
