using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One scheduled run Data Factory says succeeded: its pipeline by name, when it started and when it ended.
public sealed record JobRun(string Pipeline, DateTimeOffset Start, DateTimeOffset End);

// The jobs that ran and left no line in Logs. Every function writes a line as it answers, so a missing one means Logs may be losing failures too,
// and an empty Logs page is no longer good news. decision-a-job-that-leaves-no-line-counts-as-an-error
public static class QuietJobs
{
    // How every function's line of success reads: its name, these words, its milliseconds.
    public const string AnsweredWords = " answered in ";

    // Each quarter hour's pipeline, by the suffix it takes after the instance's prefix, with the function whose line its run leaves.
    public static IReadOnlyList<(string Pipeline, string Function)> Jobs { get; } =
    [
        ("pipeline_wake", maas.Providers.PrepareClient.FunctionName),
        ("pipeline_errors", ErrorTriage.FunctionName),
        ("pipeline_medallion", ChunkRefining.FunctionName),
    ];

    // A line travels by the Event Hub, and waits there while Data Explorer is stopped, so a run is judged only this long after it ended or the stop did.
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(20);

    // The two clocks, the factory's and the function app's, may differ by this much.
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    // A deploy writes its verdict as it ends and replaces the workers in the minutes before it, which may lose a line that was being sent.
    private static readonly TimeSpan BeforeVerdict = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AfterVerdict = TimeSpan.FromMinutes(5);

    public const string LogsType = "logs";
    public const string WroteNothing = "a job ran and wrote nothing";
    public const string WroteNothingInAnUpdate = "a job ran during an update and wrote nothing";
    public const string NotRead = "the runs of the scheduled jobs could not be read, so a silent one would be missed";

    public static string AnsweredLine(string function) => function + AnsweredWords;

    // The succeeded runs of the quarter hour's pipelines, as Data Factory's queryPipelineRuns takes it.
    public static JsonObject RunsBody(string prefix, DateTimeOffset now) => new()
    {
        ["lastUpdatedAfter"] = Iso(now - ErrorTriage.Window),
        ["lastUpdatedBefore"] = Iso(now),
        ["filters"] = new JsonArray(
            new JsonObject { ["operand"] = "PipelineName", ["operator"] = "In", ["values"] = new JsonArray(Jobs.Select(job => (JsonNode?)(prefix + job.Pipeline)).ToArray()) },
            new JsonObject { ["operand"] = "Status", ["operator"] = "Equals", ["values"] = new JsonArray("Succeeded") }),
    };

    public static IReadOnlyList<JobRun> ReadRuns(JsonNode? answer)
        => (answer?["value"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(run => run["pipelineName"] is not null && Time(run["runStart"]) is not null && Time(run["runEnd"]) is not null)
            .Select(run => new JobRun(run["pipelineName"]!.ToString(), Time(run["runStart"])!.Value, Time(run["runEnd"])!.Value))
            .ToList();

    // Each job's lines, and the verdict each deploy of an instance writes.
    public static string LinesQuery(DateTimeOffset now)
        => string.Join("\n",
            $"{EveTables.Logs}",
            $"| where Timestamp > {KustoText.Time(now - ErrorTriage.Window - Slack)}",
            $"| where {string.Join(" or ", Jobs.Select(job => $"Message contains {KustoText.Quote(AnsweredLine(job.Function))}"))} or Message startswith {KustoText.Quote(DeployVerdict)}",
            "| project Timestamp, Type, Source, Message",
            "| order by Timestamp desc",
            $"| take {ErrorTriage.MostRows}");

    private const string DeployVerdict = "Deploy of ";

    // One error row for each run whose function left no line inside it, dated to the run's end; a run a deploy overlapped is a cause of its own,
    // since a worker being replaced may lose its last lines.
    public static IReadOnlyList<ErrorRow> Silent(IReadOnlyList<JobRun> runs, IReadOnlyList<ErrorRow> lines, IReadOnlyList<ErrorRow> errors, DateTimeOffset now)
    {
        var stopped = errors.Where(ErrorTriage.MetTheStop).Select(row => row.Timestamp).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return (from run in runs
                let job = Jobs.FirstOrDefault(job => run.Pipeline.EndsWith(job.Pipeline, StringComparison.Ordinal))
                where job.Function is not null
                where run.End > now - ErrorTriage.Window && Later(run.End, stopped) <= now - Settle
                where !lines.Any(line => line.Message.Contains(AnsweredLine(job.Function), StringComparison.Ordinal)
                                         && line.Timestamp >= run.Start - Slack && line.Timestamp <= run.End + Slack)
                let instance = run.Pipeline[..^job.Pipeline.Length]
                let updating = lines.Any(line => line.Message.StartsWith($"{DeployVerdict}{instance}:", StringComparison.Ordinal)
                                                 && line.Timestamp - BeforeVerdict <= run.End && line.Timestamp + AfterVerdict >= run.Start)
                orderby run.End
                select new ErrorRow(run.End, LogsType, run.Pipeline, updating ? WroteNothingInAnUpdate : WroteNothing))
            .ToList();
    }

    private static DateTimeOffset Later(DateTimeOffset one, DateTimeOffset other) => one > other ? one : other;

    private static string Iso(DateTimeOffset when) => when.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Time(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;
}
