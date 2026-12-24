using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Providers;

namespace maas.Functions;

// The lexicon tools' entry points: each MCP tool sends its step to the lexicon-jobs hub and answers at once, and the hub's trigger runs it.
public sealed class LexiconFunctions
{
    private readonly LoadLexicon _load;
    private readonly FunctionSettings _settings;
    private readonly ILogger<LexiconFunctions> _log;

    public LexiconFunctions(LoadLexicon load, FunctionSettings settings, ILogger<LexiconFunctions> log)
    {
        _load = load;
        _settings = settings;
        _log = log;
    }

    // MCP tool: fetches a lexicon's published files into eve's storage and converts them to word and part rows.
    [Function(LoadLexicon.DownloadFunctionName)]
    public Task<IActionResult> DownloadAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + LoadLexicon.DownloadFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => Start(request, LoadLexicon.Download, LoadLexicon.DownloadFunctionName, context);

    // MCP tool: loads a downloaded lexicon's rows into its staging table.
    [Function(LoadLexicon.StageFunctionName)]
    public Task<IActionResult> StageAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + LoadLexicon.StageFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => Start(request, LoadLexicon.Stage, LoadLexicon.StageFunctionName, context);

    // MCP tool: replaces a lexicon's table with its staged rows.
    [Function(LoadLexicon.ImportFunctionName)]
    public Task<IActionResult> ImportAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + LoadLexicon.ImportFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => Start(request, LoadLexicon.Import, LoadLexicon.ImportFunctionName, context);

    // Private, run by an MCP tool: one step from the lexicon-jobs hub, as long as it takes, which host.json bounds at two hours.
    [Function(LoadLexicon.RunJobFunctionName)]
    [Description("Private, run by an MCP tool: one step of a lexicon download, stage or import, as long as it takes.")]
    public Task RunJobAsync(
        [EventHubTrigger("%" + maas.Data.SendEvent.LexiconJobsHubSetting + "%", Connection = maas.Data.SendEvent.EmbedTurnConnection, IsBatched = false)] string message,
        FunctionContext context)
        => _load.RunAsync(message, context.CancellationToken);

    private Task<IActionResult> Start(HttpRequest request, string action, string name, FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, name,
            (body, token) => _load.StartAsync(action, body, token),
            context.CancellationToken,
            adminOnly: true);
}
