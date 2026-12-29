using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What eve does on a schedule without being asked, read from the Data Factory as get_nightly answers it: each scheduled pipeline's latest run,
// its steps in order with their result and time, and when its trigger fires next, so one page answers "what ran last night, and did it work".
public static class NightlyRuns
{
    public const string FunctionName = "get_nightly";

    // The scheduled pipelines, by the suffix each takes after the instance's prefix, with the trigger that starts each and what it is for.
    public static IReadOnlyList<(string Pipeline, string Trigger, string Purpose)> Scheduled { get; } =
    [
        ("pipeline_nightly", "trigger_nightly", "every nightly job: costs and outdated summaries side by side, then validating eve"),
        ("pipeline_wake", "trigger_wake", "the one clock every five minutes: keeps Data Explorer awake, names whoever holds work up, and reads what waits for a manager"),
        ("pipeline_errors", "trigger_wake", "puts every error in Logs on the queue, one item a cause"),
        ("pipeline_medallion", "trigger_wake", "makes Silver from what was said, and Gold from Silver unless Gold is paused, and works down what is left"),
    ];

    // Why the clock does not start Silver and Gold, as get_nightly would say it; null starts them. Gold alone is held by ChunkRefining.GoldPaused. decision-the-medallion-runs-on-a-schedule-until-it-catches-up
    public static readonly string? MedallionPaused = "paused by the owner, December 29, 2026";

    // Why the clock does not start this pipeline, or null for one it starts.
    public static string? Paused(string pipeline) => pipeline.EndsWith("pipeline_medallion", StringComparison.Ordinal) ? MedallionPaused : null;

    // How far back a latest run is looked for; a pipeline with no run in this window says so.
    public static readonly TimeSpan Window = TimeSpan.FromDays(3);

    public static string QueryRunsUri(string factoryId, string apiVersion)
        => $"https://management.azure.com{factoryId}/queryPipelineRuns?api-version={apiVersion}";

    public static string QueryActivitiesUri(string factoryId, string runId, string apiVersion)
        => $"https://management.azure.com{factoryId}/pipelineruns/{runId}/queryActivityruns?api-version={apiVersion}";

    public static string TriggerUri(string factoryId, string trigger, string apiVersion)
        => $"https://management.azure.com{factoryId}/triggers/{trigger}?api-version={apiVersion}";

    // The newest run of one pipeline in the window.
    public static JsonObject QueryRunsBody(string pipeline, DateTimeOffset now) => new()
    {
        ["lastUpdatedAfter"] = (now - Window).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        ["lastUpdatedBefore"] = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        ["filters"] = new JsonArray(new JsonObject { ["operand"] = "PipelineName", ["operator"] = "Equals", ["values"] = new JsonArray(pipeline) }),
        ["orderBy"] = new JsonArray(new JsonObject { ["orderBy"] = "RunStart", ["order"] = "DESC" }),
    };

    public static JsonObject QueryActivitiesBody(DateTimeOffset start, DateTimeOffset now) => new()
    {
        ["lastUpdatedAfter"] = (start - TimeSpan.FromMinutes(5)).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        ["lastUpdatedBefore"] = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
    };

    // The newest run in a queryPipelineRuns answer, or null when there was none.
    public static JsonObject? LatestRun(JsonNode? answer)
        => (answer?["value"] as JsonArray)?.OfType<JsonObject>()
            .OrderByDescending(run => Time(run["runStart"]) ?? DateTimeOffset.MinValue).FirstOrDefault();

    // A run as the page shows it: its status, when it started and how long it took, and its error's first line when it failed.
    public static JsonObject Run(JsonObject run) => new()
    {
        ["runId"] = Text(run["runId"]),
        ["status"] = Text(run["status"]),
        ["start"] = Time(run["runStart"])?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        ["seconds"] = Seconds(run["durationInMs"]),
        ["message"] = FirstLine(Text(run["message"])),
    };

    // The steps of a run, oldest first: name, status, time taken and the error when one failed; an Execute Pipeline step is a job.
    public static JsonArray Steps(JsonNode? answer)
        => new((answer?["value"] as JsonArray)?.OfType<JsonObject>()
            .OrderBy(step => Time(step["activityRunStart"]) ?? DateTimeOffset.MaxValue)
            .Select(step => (JsonNode?)new JsonObject
            {
                ["name"] = Text(step["activityName"]),
                ["status"] = Text(step["status"]),
                ["start"] = Time(step["activityRunStart"])?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                ["seconds"] = Seconds(step["durationInMs"]),
                ["error"] = FirstLine(Text(step["error"]?["message"])),
            }).ToArray() ?? []);

    // When a schedule trigger fires next: the first of its recurrence's times after now, from its start, frequency and interval.
    public static DateTimeOffset? NextRun(JsonNode? trigger, DateTimeOffset now)
    {
        var recurrence = trigger?["properties"]?["typeProperties"]?["recurrence"];
        if (Time(recurrence?["startTime"]) is not { } start || Text(recurrence?["frequency"]) is not { } frequency)
            return null;
        int interval = recurrence?["interval"] is JsonValue value && value.TryGetValue(out int given) && given > 0 ? given : 1;
        TimeSpan step = frequency switch
        {
            "Minute" => TimeSpan.FromMinutes(interval),
            "Hour" => TimeSpan.FromHours(interval),
            "Day" => TimeSpan.FromDays(interval),
            "Week" => TimeSpan.FromDays(7 * interval),
            _ => TimeSpan.Zero,
        };
        if (step == TimeSpan.Zero)
            return null;
        if (start > now)
            return start;
        long passed = (long)Math.Floor((now - start).Ticks / (double)step.Ticks) + 1;
        return start + TimeSpan.FromTicks(step.Ticks * passed);
    }

    public static string? TriggerState(JsonNode? trigger) => Text(trigger?["properties"]?["runtimeState"]);

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static DateTimeOffset? Time(JsonNode? node)
        => Text(node) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    private static long? Seconds(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out long ms) ? ms / 1000 : node is JsonValue other && other.TryGetValue(out double msd) ? (long)(msd / 1000) : null;

    private static string? FirstLine(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
}
