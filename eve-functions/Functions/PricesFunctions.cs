using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_prices' and set_prices' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as cost is.
public sealed class PricesFunctions
{
    private readonly Prices _prices;
    private readonly FunctionSettings _settings;
    private readonly ILogger<PricesFunctions> _log;

    public PricesFunctions(Prices prices, FunctionSettings settings, ILogger<PricesFunctions> log)
    {
        _prices = prices;
        _settings = settings;
        _log = log;
    }

    [Function(PriceAnswer.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PriceAnswer.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PriceAnswer.GetFunctionName, _prices.GetAsync, context.CancellationToken, adminOnly: true);

    [Function(PriceAnswer.SetFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PriceAnswer.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PriceAnswer.SetFunctionName, _prices.SetAsync, context.CancellationToken, adminOnly: true);
}
