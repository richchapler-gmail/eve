using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_queue_items', set_queue_item's and enter_queue_asks' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the queue is the owner's and eve's.
// triage_errors' too, an admin's or eve's own identity alone: the errors pipeline calls it as the factory's identity, and the Logs page's Test box as an admin.
public sealed class QueueItemsFunctions
{
    private readonly QueueItems _queue;
    private readonly TriageErrors _triage;
    private readonly FindBottlenecks _bottlenecks;
    private readonly ReadWaitingChange _readings;
    private readonly FunctionSettings _settings;
    private readonly ILogger<QueueItemsFunctions> _log;

    public QueueItemsFunctions(QueueItems queue, TriageErrors triage, FindBottlenecks bottlenecks, ReadWaitingChange readings, FunctionSettings settings, ILogger<QueueItemsFunctions> log)
    {
        _queue = queue;
        _triage = triage;
        _bottlenecks = bottlenecks;
        _readings = readings;
        _settings = settings;
        _log = log;
    }

    [Function(QueueTable.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + QueueTable.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, QueueTable.GetFunctionName, _queue.GetAsync, context.CancellationToken, adminOnly: true);

    [Function(QueueTable.SetFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + QueueTable.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, QueueTable.SetFunctionName, _queue.SetAsync, context.CancellationToken, adminOnly: true);

    [Function(QueueAsks.FunctionName)]
    public Task<IActionResult> EnterAsksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + QueueAsks.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, QueueAsks.FunctionName, _queue.EnterAsksAsync, context.CancellationToken, adminOnly: true);

    // get_approvals, Private: the panel by the clock reads it as the owner signed in as himself, which no chat or developer can, since each comes through the gateway.
    [Function(QueueTable.GetApprovalsFunctionName)]
    public Task<IActionResult> GetApprovalsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + QueueTable.GetApprovalsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPersonAsync(request, _settings, _log, QueueTable.GetApprovalsFunctionName, _queue.GetApprovalsAsync, context.CancellationToken);

    // triage_errors, MCP tool: run by Data Factory's errors pipeline every quarter hour as the factory's identity, and by the Logs page's Test box.
    [Function(ErrorTriage.FunctionName)]
    public Task<IActionResult> TriageErrorsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ErrorTriage.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ErrorTriage.FunctionName, _triage.RunAsync, context.CancellationToken, adminOnly: true);

    // find_bottlenecks, Private: run by Data Factory's watch pipeline every five minutes as the factory's identity.
    [Function(Bottlenecks.FunctionName)]
    public Task<IActionResult> FindBottlenecksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + Bottlenecks.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, Bottlenecks.FunctionName, _bottlenecks.RunAsync, context.CancellationToken, adminOnly: true);

    // read_waiting_change, Private: run by Data Factory's watch pipeline every five minutes as the factory's identity.
    [Function(WaitingReadings.FunctionName)]
    public Task<IActionResult> ReadWaitingChangeAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + WaitingReadings.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, WaitingReadings.FunctionName, _readings.RunAsync, context.CancellationToken, adminOnly: true);
}
