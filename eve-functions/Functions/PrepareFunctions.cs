using System.ComponentModel;
using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;
using maas.Diagnostics;

namespace maas.Functions;

// The one Prepare route every caller uses, on the same invoke pattern and the same Functions.Invoke check as every other item.
// decision-what-every-channel-does-runs-once-in-the-function-app
public sealed class PrepareFunctions
{
    private const string RoutePrefix = "prepare/functions/";

    private readonly PrepareEntryPoints _entryPoints;
    private readonly FunctionSettings _settings;
    private readonly ILogger<PrepareFunctions> _log;
    private readonly AppLog _appLog;

    public PrepareFunctions(PrepareEntryPoints entryPoints, FunctionSettings settings, ILogger<PrepareFunctions> log, AppLog appLog)
    {
        _entryPoints = entryPoints;
        _settings = settings;
        _log = log;
        _appLog = appLog;
    }

    [Function("PrepareConversation")]
    [Description("Private: warms the function app before a conversation, so its first answer is not slow.")]
    public Task<IActionResult> PrepareConversationAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + "prepare_conversation/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, "prepare prepare_conversation",
            async (_, token) => LogEvidence(await _entryPoints.PrepareConversationAsync(token)),
            context.CancellationToken);

    // The popup carries only the sentence, so what ARM or the cluster actually answered goes to Logs and the host's log.
    private JsonObject LogEvidence(JsonObject report)
    {
        foreach (var step in PrepareReport.Read(report)?.Steps ?? Array.Empty<PrepareStepReport>())
        {
            if (step.Evidence.Length == 0)
                continue;

            _log.LogWarning("Prepare step {Step} is {State}: {Detail} Evidence: {Evidence}", step.Name, step.State, step.Detail, step.Evidence);
            _appLog.Warn($"Prepare step {step.Name} is {step.State}: {step.Detail} Evidence: {step.Evidence}", LogTypes.Prepare);
        }

        return report;
    }
}
