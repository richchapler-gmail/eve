using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Deploy;

// What a test deploy asks of the test instance after it deploys, as a chat would: a turn recorded, a prompt enriched, the turn read back.
// A change that deploys and does not answer fails here, before main. decision-a-test-deploy-uses-test-not-only-deploys-it
public static class TestInstanceUse
{
    // A person of its own, so nothing it writes is read as anyone's memory, and Purge finds it by name.
    public const string UserId = "test-deploy-use";

    public const string Prompt = "test deploy: does eve answer";

    // One plain fact said on every deploy, so refine_chunks has Bronze to rechunk and, said twice, a subject to distill.
    public const string Response = "The harbor lamp is green.";

    public sealed record Call(string Function, JsonObject Body);

    // In the order a chat makes them, so the turn read back is the one just sent.
    public static IReadOnlyList<Call> Calls()
        =>
        [
            new("send_event", new JsonObject { ["userId"] = UserId, ["prompt"] = Prompt, ["response"] = Response, ["confidence"] = 100 }),
            new("enrich_prompt", new JsonObject { ["userId"] = UserId, ["prompt"] = Prompt }),
            new("get_transcript_turn", new JsonObject { ["userId"] = UserId })
        ];

    public enum Outcome { Answered, NotGranted, Failed }

    // What a try came to, as the page's In Flight reads it back; nothing for a run stopped before its rows settled, which tried nothing.
    // decision-the-test-copys-last-try-is-a-line-in-logs
    public static string? TryLine(string prefix, string? rows, bool up, int notAnswering, string? change)
        => rows is not ("success" or "failure")
            ? null
            : $"Try of {prefix}: {(up ? "up" : "not answering")}, {(rows == "success" && notAnswering == 0 ? "passed" : "failed")}, "
                + (string.IsNullOrWhiteSpace(change) ? "a change with no name yet" : OneLine(change));

    // 401 and 403 are the invoke role not yet granted to the deploy identity on test, a person row, so they wait on him rather than fail the deploy;
    // anything else short of a Succeeded envelope is the change not working.
    public static (Outcome Outcome, string Detail) Judge(int status, string body)
    {
        if (status is 401 or 403)
            return (Outcome.NotGranted, $"{status}, the deploy identity does not hold the invoke role on test yet");

        if (status != 200)
            return (Outcome.Failed, $"{(status == 0 ? "no answer" : status.ToString())}: {OneLine(body)}");

        string? said = null;
        try
        {
            said = JsonNode.Parse(body)?["status"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
        }

        if (said != "Succeeded")
            return (Outcome.Failed, $"200 with status {said ?? "unreadable"}: {OneLine(body)}");

        return MemoryFailure(body) is { } failure
            ? (Outcome.Failed, $"200, without memory: {failure}")
            : (Outcome.Answered, "200, Succeeded");
    }

    // How enrich_prompt says, under its answer's last rule, that it answered without memory; it still says Succeeded, so a chat gets the instructions.
    private static readonly string[] WithoutMemory = ["recall failed", "memories not read", "instructions not read", "vector not made", "failed"];

    private static string? MemoryFailure(string body)
    {
        if (JsonNode.Parse(body)?["output"] is not JsonValue value || !value.TryGetValue(out string? output))
            return null;

        int rule = output.LastIndexOf($"\n{PackedPromptReport.SectionRule}\n", StringComparison.Ordinal);
        return rule < 0
            ? null
            : output[rule..].Split('\n').FirstOrDefault(line => WithoutMemory.Any(label => line.StartsWith($"{label}: ", StringComparison.Ordinal))) is { } line ? OneLine(line) : null;
    }

    // One run of the ask pipeline, read as the call it made; a run that failed carries the function's own error.
    public static (Outcome Outcome, string Detail) JudgeRun(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities)
        => JudgeCall(status, message, activities, DataFactoryPipelinePublication.AskActivity).Verdict;

    // One run of the medallion pipeline: refine_chunks says Succeeded whatever became of each person's Re-Chunk and Distill, so what it says of each is read.
    public static (Outcome Outcome, string Detail) JudgeLearning(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities)
    {
        var (verdict, output) = JudgeCall(status, message, activities, DataFactoryPipelinePublication.RefineActivity);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;

        var refined = JsonNode.Parse(output!)?["output"] as JsonObject;
        var said = (refined?["people"] as JsonArray ?? []).SelectMany(person =>
            (person?["distilled"] as JsonArray ?? []).Select(subject => subject?["message"]).Prepend(person?["rechunk"])).Append(refined?["message"]);
        return said.Select(line => line?.ToString() ?? string.Empty).FirstOrDefault(line => FailedToLearn.Any(line.StartsWith)) is { } failure
            ? (Outcome.Failed, $"200, without learning: {OneLine(failure)}")
            : (Outcome.Answered, OneLine(refined?["message"]?.ToString() is { Length: > 0 } summary ? summary : verdict.Detail));
    }

    // How rechunk_chunks and distill_chunks begin the message of a model call that failed or could not be read, and refine_chunks one it skipped.
    private static readonly string[] FailedToLearn = ["Re-Chunk failed", "Re-Chunk read no facts", "Distilling failed", ChunkRefining.SkippedPrefix];

    private static ((Outcome Outcome, string Detail) Verdict, string? Output) JudgeCall(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities, string activityName)
    {
        if (status is null)
            return ((Outcome.Failed, "nothing in the time allowed"), null);
        if (status != "Succeeded")
            return ((Outcome.Failed, $"{status}: {OneLine(message)}"), null);

        return activities.FirstOrDefault(activity => activity.Name == activityName)?.Output is { } output
            ? (Judge(200, output), output)
            : ((Outcome.Failed, "a run whose answer could not be read"), null);
    }

    private static string OneLine(string? text)
    {
        string line = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return line.Length <= 300 ? line : line[..300];
    }
}
