using System.ComponentModel;
using System.Threading.Tasks;
using maas.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// Enrich's HTTP entry points, on the routes the clients compose; Prepare has its own, in PrepareFunctions.
// Anonymous at the host because Easy Auth validates the token and CheckCaller refuses any caller without the invoke app role.
public sealed class EnrichFunctions
{
    private const string RoutePrefix = FunctionAppRoutes.FunctionsItem + "/";

    private readonly EnrichEntryPoints _entryPoints;
    private readonly FunctionSettings _settings;
    private readonly ILogger<EnrichFunctions> _log;

    public EnrichFunctions(EnrichEntryPoints entryPoints, FunctionSettings settings, ILogger<EnrichFunctions> log)
    {
        _entryPoints = entryPoints;
        _settings = settings;
        _log = log;
    }

    // enrich_prompt, every channel's Enrich: Eve MCP's tool, the gateway naming the person, and the desktop, asking for the whole record.
    [Function(EnrichClient.FunctionName)]
    public Task<IActionResult> EnrichPromptAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + EnrichClient.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EnrichClient.FunctionName,
            (body, token) => _entryPoints.EnrichPromptAsync(body, token),
            context.CancellationToken,
            adminOnly: false);

    [Function(maas.Data.NodeRecall.FunctionName)]
    public Task<IActionResult> TryRecallAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + maas.Data.NodeRecall.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, maas.Data.NodeRecall.FunctionName, _entryPoints.TryRecallAsync, context.CancellationToken, adminOnly: true);

    // enrich_prompt as a stream: a status line each second, which steps have run, which are running and for how long, then its whole record, so
    // the prompt bubble shows what Enrich is doing while it does it.
    [Function(EnrichClient.StreamFunctionName)]
    [Description("Private: enrich_prompt as a stream, a status line each second and then its whole record.")]
    public Task<IActionResult> EnrichStreamAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + EnrichClient.StreamFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.StreamAsync(request, _settings, _log, EnrichClient.StreamFunctionName,
            (body, onText, token) => _entryPoints.EnrichAsync(body, token, (status, sent) => onText(status.ToJsonString(), sent)),
            context.CancellationToken);

    [Function(EnrichClient.FingerprintFunctionName)]
    [Description("Private: a hash of what Enrich runs on, so two copies can be told apart.")]
    public Task<IActionResult> FingerprintAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + EnrichClient.FingerprintFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, EnrichClient.FingerprintFunctionName,
            (_, _) => Task.FromResult(EnrichEntryPoints.Fingerprint()),
            context.CancellationToken);

    [Function(EnrichClient.DiagnoseFunctionName)]
    [Description("Private: checks that Enrich can reach what it needs.")]
    public Task<IActionResult> DiagnoseAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + EnrichClient.DiagnoseFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, EnrichClient.DiagnoseFunctionName,
            (_, token) => _entryPoints.DiagnoseAsync(token),
            context.CancellationToken);
}
