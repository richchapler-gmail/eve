using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_queue_items', set_queue_item's and enter_queue_asks' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the queue is the owner's and eve's.
public sealed class QueueItemsFunctions
{
    private readonly QueueItems _queue;
    private readonly FunctionSettings _settings;
    private readonly ILogger<QueueItemsFunctions> _log;

    public QueueItemsFunctions(QueueItems queue, FunctionSettings settings, ILogger<QueueItemsFunctions> log)
    {
        _queue = queue;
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
}
