using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_functions' HTTP entry point, on the route Eve MCP's tool calls; an admin's alone.
public sealed class GetFunctionsFunctions
{
    private readonly GetFunctions _functions;
    private readonly FunctionSettings _settings;
    private readonly ILogger<GetFunctionsFunctions> _log;

    public GetFunctionsFunctions(GetFunctions functions, FunctionSettings settings, ILogger<GetFunctionsFunctions> log)
    {
        _functions = functions;
        _settings = settings;
        _log = log;
    }

    [Function(FunctionList.FunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + FunctionList.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, FunctionList.FunctionName, _functions.GetAsync, context.CancellationToken, adminOnly: true);
}
