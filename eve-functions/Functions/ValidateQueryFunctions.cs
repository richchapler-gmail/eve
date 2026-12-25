using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// validate_query's HTTP entry point, on the route Eve MCP's tool calls; an admin's alone, since a plan names eve's tables.
public sealed class ValidateQueryFunctions
{
    private readonly ValidateQuery _validate;
    private readonly FunctionSettings _settings;
    private readonly ILogger<ValidateQueryFunctions> _log;

    public ValidateQueryFunctions(ValidateQuery validate, FunctionSettings settings, ILogger<ValidateQueryFunctions> log)
    {
        _validate = validate;
        _settings = settings;
        _log = log;
    }

    [Function(QueryRules.FunctionName)]
    public Task<IActionResult> ValidateAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + QueryRules.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, QueryRules.FunctionName, _validate.ValidateAsync, context.CancellationToken, adminOnly: true);
}
