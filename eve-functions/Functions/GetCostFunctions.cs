using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// get_cost's HTTP entry point, on the route Eve MCP's tool calls; an admin's alone, as cost is the owner's to read.
public sealed class GetCostFunctions
{
    private readonly GetCost _cost;
    private readonly FunctionSettings _settings;
    private readonly ILogger<GetCostFunctions> _log;

    public GetCostFunctions(GetCost cost, FunctionSettings settings, ILogger<GetCostFunctions> log)
    {
        _cost = cost;
        _settings = settings;
        _log = log;
    }

    [Function(GetCost.FunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + GetCost.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, GetCost.FunctionName, _cost.ReadAsync, context.CancellationToken, adminOnly: true);
}
