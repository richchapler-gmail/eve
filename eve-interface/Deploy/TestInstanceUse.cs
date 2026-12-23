using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace maas.Deploy;

// What a test deploy asks of the test instance after it deploys, as a chat would: a turn recorded, a prompt enriched, the turn read back.
// A change that deploys and does not answer fails here, before main. decision-a-test-deploy-uses-test-not-only-deploys-it
public static class TestInstanceUse
{
    // A person of its own, so nothing it writes is read as anyone's memory, and Purge finds it by name.
    public const string UserId = "test-deploy-use";

    public const string Prompt = "test deploy: does eve answer";

    public sealed record Call(string Function, JsonObject Body);

    // In the order a chat makes them, so the turn read back is the one just sent.
    public static IReadOnlyList<Call> Calls()
        =>
        [
            new("send_event", new JsonObject { ["userId"] = UserId, ["prompt"] = Prompt, ["response"] = "yes", ["confidence"] = 100 }),
            new("enrich_prompt", new JsonObject { ["userId"] = UserId, ["prompt"] = Prompt }),
            new("get_transcript_turn", new JsonObject { ["userId"] = UserId })
        ];

    public enum Outcome { Answered, NotGranted, Failed }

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

        return said == "Succeeded"
            ? (Outcome.Answered, "200, Succeeded")
            : (Outcome.Failed, $"200 with status {said ?? "unreadable"}: {OneLine(body)}");
    }

    private static string OneLine(string? text)
    {
        string line = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return line.Length <= 300 ? line : line[..300];
    }
}
