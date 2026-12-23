using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_decisions' and set_decision's HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the queue is.
public sealed class DecisionsFunctions
{
    private readonly Decisions _decisions;
    private readonly FunctionSettings _settings;
    private readonly ILogger<DecisionsFunctions> _log;

    public DecisionsFunctions(Decisions decisions, FunctionSettings settings, ILogger<DecisionsFunctions> log)
    {
        _decisions = decisions;
        _settings = settings;
        _log = log;
    }

    [Function(DecisionsTable.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + DecisionsTable.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, DecisionsTable.GetFunctionName, _decisions.GetAsync, context.CancellationToken, adminOnly: true);

    [Function(DecisionsTable.SetFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + DecisionsTable.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, DecisionsTable.SetFunctionName, _decisions.SetAsync, context.CancellationToken, adminOnly: true);
}
