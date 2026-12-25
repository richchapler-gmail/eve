using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Providers;

namespace maas.Functions;

// The shared purge functions' HTTP entry points, one per kind of record, called by the desktop as the signed-in person, and purge_data, the
// MCP tool over all four, which a press on the web page starts and a chat only asks for;
// it erases the asking person's own rows and refuses a call that names anyone else's.
public sealed class SharedPurgeFunctions
{
    private readonly SharedPurgeEntryPoints _entryPoints;
    private readonly maas.Data.OwnerPress _press;
    private readonly FunctionSettings _settings;
    private readonly ILogger<SharedPurgeFunctions> _log;

    public SharedPurgeFunctions(SharedPurgeEntryPoints entryPoints, maas.Data.OwnerPress press, FunctionSettings settings, ILogger<SharedPurgeFunctions> log)
    {
        _entryPoints = entryPoints;
        _press = press;
        _settings = settings;
        _log = log;
    }

    [Function(maas.Purge.PurgeRecordedData.ToolName)]
    public Task<IActionResult> PurgeDataAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + maas.Purge.PurgeRecordedData.ToolName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPressedAsync(request, _settings, _log, _press, maas.Purge.PurgeRecordedData.ToolName, context.CancellationToken);

    [Function(SharedPurgeEntryPoints.PurgeTranscriptsFunctionName)]
    [Description("Private: empties what was said, for one person or for everyone.")]
    public Task<IActionResult> PurgeTranscriptsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.SharedItem + "/functions/" + FunctionAppRoutes.PurgeTranscriptsFunction + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, SharedPurgeEntryPoints.PurgeTranscriptsFunctionName,
            (body, token) => _entryPoints.PurgeTranscriptsAsync(body, token),
            context.CancellationToken);

    [Function(SharedPurgeEntryPoints.PurgeGraphFunctionName)]
    [Description("Private: empties the nouns and links built from what was said.")]
    public Task<IActionResult> PurgeGraphAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.SharedItem + "/functions/" + FunctionAppRoutes.PurgeGraphFunction + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, SharedPurgeEntryPoints.PurgeGraphFunctionName,
            (body, token) => _entryPoints.PurgeGraphAsync(body, token),
            context.CancellationToken);

    [Function(SharedPurgeEntryPoints.PurgeLogsFunctionName)]
    [Description("Private: empties Logs.")]
    public Task<IActionResult> PurgeLogsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.SharedItem + "/functions/" + FunctionAppRoutes.PurgeLogsFunction + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, SharedPurgeEntryPoints.PurgeLogsFunctionName,
            (body, token) => _entryPoints.PurgeLogsAsync(body, token),
            context.CancellationToken);

    [Function(SharedPurgeEntryPoints.PurgeCostsFunctionName)]
    [Description("Private: empties Costs, for everyone at once.")]
    public Task<IActionResult> PurgeCostsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.SharedItem + "/functions/" + FunctionAppRoutes.PurgeCostsFunction + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, SharedPurgeEntryPoints.PurgeCostsFunctionName,
            (body, token) => _entryPoints.PurgeCostsAsync(body, token),
            context.CancellationToken);
}
