using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// What a chat asked for that only a person's press starts, listed and answered: get_waiting_asks for an admin, answer_waiting_ask for an admin on
// eve's web page alone. decision-four-actions-start-only-from-a-press-on-the-web-page
public sealed class OwnerPressFunctions
{
    private readonly OwnerPress _press;
    private readonly FunctionSettings _settings;
    private readonly ILogger<OwnerPressFunctions> _log;

    public OwnerPressFunctions(OwnerPress press, FunctionSettings settings, ILogger<OwnerPressFunctions> log)
    {
        _press = press;
        _settings = settings;
        _log = log;
    }

    // get_waiting_asks, MCP tool: what waits for the asking person's press.
    [Function(OwnerPress.ListFunctionName)]
    public Task<IActionResult> ListAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OwnerPress.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OwnerPress.ListFunctionName, _press.ListAsync, context.CancellationToken, adminOnly: true);

    // answer_waiting_ask, MCP tool: a waiting ask started or dropped, from the web page alone.
    [Function(OwnerPress.AnswerFunctionName)]
    public Task<IActionResult> AnswerAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OwnerPress.AnswerFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPageAsync(request, _settings, _log, OwnerPress.AnswerFunctionName, _press.AnswerAsync, null, context.CancellationToken);
}
