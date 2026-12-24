using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using maas.Data;
using maas.Providers;

namespace maas.Functions;

// What one of eve's own, a worker or a manager signed in as itself, may ask of her: the queue, Logs, decisions and its own instructions, never a
// person's memories and never an admin's tools. decision-eves-own-sign-in-with-the-least-each-needs
public static class AgentAccess
{
    // The agent's name in the body the work reads, written only by the function app from the gateway's Eve-Agent.
    public const string AgentField = "askingAgent";

    private static readonly string[] Everyones =
    [
        QueueTable.GetFunctionName, QueueTable.SetFunctionName, LogQuery.ReadLogsFunctionName, LogsPage.FunctionName,
        DecisionsTable.GetFunctionName, DecisionsTable.SetFunctionName, ConfigureAnswer.GetInstructionsFunctionName, TranscribeClient.SendFunctionName,
    ];

    // A manager's extra reads, the figures its job is to judge; nothing here changes anything.
    private static readonly Dictionary<string, string[]> Extras = new(StringComparer.Ordinal)
    {
        ["Cost Manager"] = [CostAnswer.FunctionName, PriceAnswer.GetFunctionName, DataSize.FunctionName],
        ["Hardware Manager"] = [HearthWork.GetStatusFunctionName],
    };

    // Why a call is refused, or null when it may run. A report is all one of them may record, since anything else sent is kept as a memory.
    public static string? Refusal(string agent, string functionName, JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!QueueTable.IsEves(agent) || agent == QueueTable.Eve)
            return $"{agent} is not the name of a worker or a manager, so it may call nothing. The owner lists them in the gateway's agents named value.";
        if (!Everyones.Contains(functionName, StringComparer.Ordinal) && !(Extras.TryGetValue(agent, out string[]? extra) && extra.Contains(functionName, StringComparer.Ordinal)))
            return $"{agent} may not call {functionName}: one of eve's own reads and writes the queue, Logs and decisions, and nothing that is the owner's.";
        if (functionName == TranscribeClient.SendFunctionName && TranscribeEntryPoints.ScheduledPrompt(body) is null)
            return $"{agent} may only send a scheduled run's report, whose prompt opens {ScheduledRun.Prefix}, since anything else is kept as a memory.";
        return null;
    }

    // The agent asking, as the function app wrote it in the body, or null for a person, a chat or eve herself.
    public static string? Asking(JsonObject body) => body[AgentField] is JsonValue value && value.TryGetValue(out string? name) && name.Length > 0 ? name : null;
}
