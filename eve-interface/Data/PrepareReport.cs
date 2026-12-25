using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the Prepare function answers, read by both channels from one file; Detail is what a person is shown, Evidence what the service answered, for logs only.
// decision-what-every-channel-does-runs-once-in-the-function-app
public sealed record PrepareStepReport(string Name, string Kind, string State, long Ms, string Detail, string Evidence = "")
{
    public const string Blocking = "blocking";
    public const string Warming = "warming";

    public const string Ready = "ready";
    public const string Starting = "starting";
    public const string Failed = "failed";

    public bool IsBlocking => string.Equals(Kind, Blocking, StringComparison.Ordinal);

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["name"] = Name,
            ["kind"] = Kind,
            ["state"] = State,
            ["ms"] = Ms,
            ["detail"] = Detail
        };

        if (Evidence.Length > 0)
            json["evidence"] = Evidence;

        return json;
    }
}

public sealed record PrepareReport(string ClusterState, IReadOnlyList<PrepareStepReport> Steps, long TotalMs)
{
    // Ready when every blocking step is; a warming step's failure is reported and never holds a conversation back.
    public bool Ready => Steps.Where(step => step.IsBlocking).All(step => step.State == PrepareStepReport.Ready);

    public bool BlockingFailed => Steps.Any(step => step.IsBlocking && step.State == PrepareStepReport.Failed);

    // What ARM or the cluster actually answered, for Logs: a line for each step that has something to show.
    public IEnumerable<string> EvidenceLines => Steps.Where(step => step.Evidence.Length > 0).Select(step => $"Prepare step {step.Name} is {step.State}: {step.Detail} Evidence: {step.Evidence}");

    public PrepareStepReport? FirstUnreadyBlocking => Steps.FirstOrDefault(step => step.IsBlocking && step.State != PrepareStepReport.Ready);

    public JsonObject ToJson()
    {
        var steps = new JsonArray();
        foreach (var step in Steps)
            steps.Add(step.ToJson());

        return new JsonObject
        {
            ["ok"] = Ready,
            ["clusterState"] = ClusterState,
            ["steps"] = steps,
            ["totalMs"] = TotalMs
        };
    }

    // Null when the output is not a report, so a caller cannot mistake a malformed answer for a ready one.
    public static PrepareReport? Read(JsonNode? output)
    {
        if (output is not JsonObject root || root["steps"] is not JsonArray array)
            return null;

        var steps = new List<PrepareStepReport>();
        foreach (var node in array)
        {
            if (node is not JsonObject step)
                continue;

            steps.Add(new PrepareStepReport(
                Text(step["name"]),
                Text(step["kind"]),
                Text(step["state"]),
                Number(step["ms"]),
                Text(step["detail"]),
                Text(step["evidence"])));
        }

        return new PrepareReport(Text(root["clusterState"]), steps, Number(root["totalMs"]));
    }

    // The one line written to the conversation's Prepare record: each step with its time and, when it is not ready, why and what the service answered.
    public string Describe()
        => string.Join(", ", Steps.Select(step =>
            step.State == PrepareStepReport.Ready
                ? $"{step.Name} {step.Ms} ms"
                : step.Evidence.Length > 0
                    ? $"{step.Name} {step.Ms} ms {step.State.ToUpperInvariant()}: {step.Detail} ({step.Evidence})"
                    : $"{step.Name} {step.Ms} ms {step.State.ToUpperInvariant()}: {step.Detail}"));

    private static string Text(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

    private static long Number(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out long number) ? number : 0;
}

// The function's decision about the cluster, from the state ARM reports; pure so every state is tested without Azure.
public static class PrepareClusterDecision
{
    public const string StepName = "start Azure Data Explorer";

    public const string Running = "Running";
    public const string Stopped = "Stopped";

    // States that end in Running without anyone asking again; anything else will not, and a person has to look.
    private static readonly string[] OnTheWay = ["Starting", "Stopping", "Updating", "Creating"];

    public static (bool RequestStart, string State, string Detail) For(string clusterName, string? armState)
    {
        string state = string.IsNullOrWhiteSpace(armState) ? "unknown" : armState.Trim();

        if (string.Equals(state, Running, StringComparison.OrdinalIgnoreCase))
            return (false, PrepareStepReport.Ready, $"{clusterName} is Running");

        if (string.Equals(state, Stopped, StringComparison.OrdinalIgnoreCase))
            return (true, PrepareStepReport.Starting, $"{clusterName} was Stopped; Azure has been asked to start it");

        if (string.Equals(state, "Stopping", StringComparison.OrdinalIgnoreCase))
            return (false, PrepareStepReport.Starting, $"{clusterName} is Stopping; it is asked to start once it has stopped");

        if (OnTheWay.Contains(state, StringComparer.OrdinalIgnoreCase))
            return (false, PrepareStepReport.Starting, $"{clusterName} is {state}; a start usually takes several minutes");

        return (false, PrepareStepReport.Failed, $"{clusterName} is {state}, which Prepare cannot start; check it in the Azure portal");
    }

    // What a person is told when the cluster's state could not be read, by the status ARM answered; null when no answer came back.
    public static string ReadFailed(string clusterName, int? armStatus) => armStatus switch
    {
        403 => $"The function app is not allowed to read {clusterName} yet. Run Deploy All; the Role Assignment for the Function App on Data Explorer grants it.",
        404 => $"{clusterName} was not found. Run Deploy All; the Azure Data Explorer row creates it.",
        { } status => $"{clusterName} could not be read; Azure answered {status}. The function app's log has the details.",
        null => $"{clusterName} could not be read. The function app's log has the details."
    };
}

// What a person is shown while a blocking step resolves; the desktop's popup and its tests read the same words.
public static class PrepareStatusText
{
    public const string Checking = "Checking resources";
    public const string RunningLine = "Reloading";

    public const string NoPrepareSentence =
        "Azure Data Explorer is stopped, and eve cannot reach the Prepare function to start it. Sign in, deploy the Call Handler, or start the cluster from the Azure portal.";

    public const string AskingLine = "Preparing";
    public const string StartingDataExplorerLine = "Starting Data Explorer";

    // The status word of the first blocking step not yet ready; the cluster's step says what it is doing rather than the ARM state it read.
    public static string StatusOf(PrepareReport report)
    {
        if (report.Ready)
            return RunningLine;

        var step = report.FirstUnreadyBlocking!;
        if (string.Equals(step.Name, PrepareClusterDecision.StepName, StringComparison.Ordinal)
            && string.Equals(step.State, PrepareStepReport.Starting, StringComparison.Ordinal))
            return StartingDataExplorerLine;

        return $"{(step.Detail.Length > 0 ? step.Detail : step.Name)}";
    }

    // The status with the Central time of the last answer, so a person watching can see each poll land; a failed poll keeps the last status.
    public static string Polled(string status, DateTimeOffset? answeredAt, bool retrying)
    {
        string retry = retrying ? ", retrying" : string.Empty;
        return answeredAt is { } at
            ? $"{status}: last check {CentralClock(at)}{retry}"
            : $"{status}: no answer yet{retry}";
    }

    // Hours, minutes and seconds in Central time without a zone suffix, as the popup has room for one short clock.
    public static string CentralClock(DateTimeOffset at)
    {
        var zone = DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone);
        var local = zone is null ? at : TimeZoneInfo.ConvertTime(at, zone);
        return local.ToString("H:mm:ss", CultureInfo.InvariantCulture);
    }
}
