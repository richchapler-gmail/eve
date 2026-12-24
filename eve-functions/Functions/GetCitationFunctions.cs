using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// get_citation's HTTP entry point, on the route Eve MCP's tool calls; anonymous at the host because Easy Auth validates the token and CheckCaller refuses the rest.
public sealed class GetCitationFunctions
{
    private readonly GetCitation _getCitation;
    private readonly FunctionSettings _settings;
    private readonly ILogger<GetCitationFunctions> _log;

    public GetCitationFunctions(GetCitation getCitation, FunctionSettings settings, ILogger<GetCitationFunctions> log)
    {
        _getCitation = getCitation;
        _settings = settings;
        _log = log;
    }

    [Function(Citations.FunctionName)]
    public Task<IActionResult> GetCitationAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + Citations.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, Citations.FunctionName,
            (body, token) => _getCitation.CiteAsync(body, token),
            context.CancellationToken,
            adminOnly: false);
}
