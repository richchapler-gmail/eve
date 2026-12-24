using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Providers;

namespace maas.Functions;

// The benchmark loading tools' entry points: each MCP tool sends its step to the benchmark-jobs hub and answers at once, and the hub's trigger
// runs it. Its own class, beside BenchmarkFunctions' readers, so a rewrite of one cannot drop the other, as build 1.2026.1212.119 did.
public sealed class BenchmarkLoadFunctions
{
    private readonly LoadBenchmark _load;
    private readonly FunctionSettings _settings;
    private readonly ILogger<BenchmarkLoadFunctions> _log;

    public BenchmarkLoadFunctions(LoadBenchmark load, FunctionSettings settings, ILogger<BenchmarkLoadFunctions> log)
    {
        _load = load;
        _settings = settings;
        _log = log;
    }

    // MCP tool: fetches a benchmark set's published files into eve's storage, each only when its source has changed since the copy kept.
    [Function(LoadBenchmark.DownloadFunctionName)]
    public Task<IActionResult> DownloadAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + LoadBenchmark.DownloadFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => Start(request, LoadBenchmark.Download, LoadBenchmark.DownloadFunctionName, context);

    // MCP tool: loads a downloaded set's questions and sessions into Questions and Conversations.
    [Function(LoadBenchmark.ImportFunctionName)]
    public Task<IActionResult> ImportAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + LoadBenchmark.ImportFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => Start(request, LoadBenchmark.Import, LoadBenchmark.ImportFunctionName, context);

    // MCP tool: writes an imported set's questions into StagedBenchmarkTurns, ready to play.
    [Function(LoadBenchmark.StageFunctionName)]
    public Task<IActionResult> StageAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + LoadBenchmark.StageFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => Start(request, LoadBenchmark.Stage, LoadBenchmark.StageFunctionName, context);

    // Private, run by an MCP tool: one step from the benchmark-jobs hub, as long as it takes, which host.json bounds at two hours.
    [Function(LoadBenchmark.RunJobFunctionName)]
    [Description("Private, run by an MCP tool: one step of a benchmark download, import or stage, as long as it takes.")]
    public Task RunJobAsync(
        [EventHubTrigger("%" + maas.Data.SendEvent.BenchmarkJobsHubSetting + "%", Connection = maas.Data.SendEvent.EmbedTurnConnection, IsBatched = false)] string message,
        FunctionContext context)
        => _load.RunAsync(message, context.CancellationToken);

    private Task<IActionResult> Start(HttpRequest request, string action, string name, FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, name,
            (body, token) => _load.StartAsync(action, body, token),
            context.CancellationToken,
            adminOnly: true);
}
