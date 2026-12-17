using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_words', list_locations' and list_names' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the lexicons are.
public sealed class MetadataFunctions
{
    private readonly Metadata _metadata;
    private readonly FunctionSettings _settings;
    private readonly ILogger<MetadataFunctions> _log;

    public MetadataFunctions(Metadata metadata, FunctionSettings settings, ILogger<MetadataFunctions> log)
    {
        _metadata = metadata;
        _settings = settings;
        _log = log;
    }

    [Function(LexiconWords.GetFunctionName)]
    public Task<IActionResult> GetWordsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + LexiconWords.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, LexiconWords.GetFunctionName, _metadata.GetWordsAsync, context.CancellationToken, adminOnly: true);

    [Function(GeoNamesLocations.ListLocationsFunctionName)]
    public Task<IActionResult> ListLocationsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + GeoNamesLocations.ListLocationsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, GeoNamesLocations.ListLocationsFunctionName, _metadata.ListLocationsAsync, context.CancellationToken, adminOnly: true);

    [Function(NameWords.ListFunctionName)]
    public Task<IActionResult> ListNamesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NameWords.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NameWords.ListFunctionName, _metadata.ListNamesAsync, context.CancellationToken, adminOnly: true);
}
