using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_transcripts', get_chunks', get_cache's and get_graph's HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the
// desktop's Operational pages are.
public sealed class OperationalFunctions
{
    private readonly OperationalTools _operational;
    private readonly FunctionSettings _settings;
    private readonly ILogger<OperationalFunctions> _log;

    public OperationalFunctions(OperationalTools operational, FunctionSettings settings, ILogger<OperationalFunctions> log)
    {
        _operational = operational;
        _settings = settings;
        _log = log;
    }

    [Function(OperationalAnswer.GetTranscriptsFunctionName)]
    public Task<IActionResult> GetTranscriptsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetTranscriptsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetTranscriptsFunctionName, _operational.GetTranscriptsAsync, context.CancellationToken, adminOnly: true);

    [Function(OperationalAnswer.GetChunksFunctionName)]
    public Task<IActionResult> GetChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetChunksFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetChunksFunctionName, _operational.GetChunksAsync, context.CancellationToken, adminOnly: true);

    [Function(OperationalAnswer.GetCacheFunctionName)]
    public Task<IActionResult> GetCacheAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetCacheFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetCacheFunctionName, _operational.GetCacheAsync, context.CancellationToken, adminOnly: true);

    [Function(OperationalAnswer.GetGraphFunctionName)]
    public Task<IActionResult> GetGraphAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetGraphFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetGraphFunctionName, _operational.GetGraphAsync, context.CancellationToken, adminOnly: true);
}
