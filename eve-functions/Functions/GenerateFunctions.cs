using System.ComponentModel;
using System.Threading.Tasks;
using maas.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// fnGenerate and its children, each routed by its own name, functions/<name>/invoke; Prepare has its own, in PrepareFunctions.
// Anonymous at the host because Easy Auth validates the token and CheckCaller refuses any caller without the invoke app role.
public sealed class GenerateFunctions
{
    private const string RoutePrefix = FunctionAppRoutes.FunctionsItem + "/";

    private readonly GenerateEntryPoints _entryPoints;
    private readonly FunctionSettings _settings;
    private readonly ILogger<GenerateFunctions> _log;

    public GenerateFunctions(GenerateEntryPoints entryPoints, FunctionSettings settings, ILogger<GenerateFunctions> log)
    {
        _entryPoints = entryPoints;
        _settings = settings;
        _log = log;
    }

    [Function(GenerateClient.FunctionName)]
    [Description("Private: one model call, its answer whole.")]
    public Task<IActionResult> GenerateAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + GenerateClient.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, GenerateClient.FunctionName,
            (body, token) => _entryPoints.GenerateAsync(GenerateArguments.FromWire(body), token),
            context.CancellationToken);

    // The same call, streamed, for a client that shows the answer as it is written; the desktop's chat does.
    [Function(GenerateClient.StreamFunctionName)]
    [Description("Private: the same model call, streamed as it is written.")]
    public Task<IActionResult> StreamAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + GenerateClient.StreamFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.StreamAsync(request, _settings, _log, GenerateClient.StreamFunctionName,
            (body, onText, token) => _entryPoints.GenerateStreamAsync(GenerateArguments.FromWire(body), onText, token),
            context.CancellationToken);

    [Function(GenerateClient.FingerprintFunctionName)]
    [Description("Private: a hash of the instruction the model call carries.")]
    public Task<IActionResult> FingerprintAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + GenerateClient.FingerprintFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, GenerateClient.FingerprintFunctionName,
            (_, _) => Task.FromResult(GenerateEntryPoints.Fingerprint()),
            context.CancellationToken);

    [Function(GenerateClient.DiagnoseKeyFunctionName)]
    [Description("Private: checks that the Anthropic key works.")]
    public Task<IActionResult> DiagnoseKeyAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + GenerateClient.DiagnoseKeyFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, GenerateClient.DiagnoseKeyFunctionName,
            (_, token) => _entryPoints.DiagnoseKeyAsync(token),
            context.CancellationToken);
}
