using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// run_turn's HTTP entry point, on the invoke pattern and the Functions.Invoke check every other item uses.
// decision-run-turn-is-the-shared-turn
public sealed class TurnFunctions
{
    private const string RoutePrefix = "turn/functions/";

    private readonly TurnEntryPoints _entryPoints;
    private readonly FunctionSettings _settings;
    private readonly ILogger<TurnFunctions> _log;

    public TurnFunctions(TurnEntryPoints entryPoints, FunctionSettings settings, ILogger<TurnFunctions> log)
    {
        _entryPoints = entryPoints;
        _settings = settings;
        _log = log;
    }

    [Function("TurnRunTurn")]
    [Description("Private: one whole turn over HTTP, prompt to recorded answer, as a trial runs it.")]
    public Task<IActionResult> RunTurnAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + TurnEntryPoints.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, TurnEntryPoints.FunctionName,
            (body, token) => _entryPoints.RunTurnAsync(TurnArguments.FromWire(body), token),
            context.CancellationToken);
}
