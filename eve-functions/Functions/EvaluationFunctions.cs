using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Providers;

namespace maas.Functions;

// The evaluation tools' HTTP edges, each a function and an MCP tool of one name.
public sealed class EvaluationFunctions
{
    private readonly EvaluationTools _tools;
    private readonly FunctionSettings _settings;
    private readonly ILogger<EvaluationFunctions> _log;

    public EvaluationFunctions(EvaluationTools tools, FunctionSettings settings, ILogger<EvaluationFunctions> log)
    {
        _tools = tools;
        _settings = settings;
        _log = log;
    }

    // MCP tool: every evaluation, or one written out for create_evaluation.
    [Function(EvaluationTools.ListFunctionName)]
    public Task<IActionResult> ListAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + EvaluationTools.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EvaluationTools.ListFunctionName, _tools.ListAsync, context.CancellationToken, adminOnly: true);

    // MCP tool: saves an evaluation from its JSON.
    [Function(EvaluationTools.CreateFunctionName)]
    public Task<IActionResult> CreateAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + EvaluationTools.CreateFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EvaluationTools.CreateFunctionName, _tools.CreateAsync, context.CancellationToken, adminOnly: true);

    // MCP tool: queues and starts a run of an evaluation, held to Smoke Test sizes.
    [Function(EvaluationTools.RunFunctionName)]
    public Task<IActionResult> RunAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + EvaluationTools.RunFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EvaluationTools.RunFunctionName, _tools.RunAsync, context.CancellationToken, adminOnly: true);

    // MCP tool: a run's trials, or the newest runs.
    [Function(EvaluationTools.ReadFunctionName)]
    public Task<IActionResult> ReadAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + EvaluationTools.ReadFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EvaluationTools.ReadFunctionName, _tools.ReadAsync, context.CancellationToken, adminOnly: true);

    // MCP tool: one run as data, for the web's Run tab; an admin's alone, as a Packed Prompt holds eve's instructions.
    [Function(maas.Data.RunDetail.FunctionName)]
    public Task<IActionResult> DetailAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + maas.Data.RunDetail.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, maas.Data.RunDetail.FunctionName, _tools.DetailAsync, context.CancellationToken, adminOnly: true);

    // MCP tool: a thumb up or down on one answer; an admin's alone, as judging eve's answers is the owner's and eve's.
    [Function(maas.Data.AnswerThumbs.SetFunctionName)]
    public Task<IActionResult> SetThumbAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + maas.Data.AnswerThumbs.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, maas.Data.AnswerThumbs.SetFunctionName, _tools.SetThumbAsync, context.CancellationToken, adminOnly: true);

    // MCP tool: every answer holding a thumb, down unless asked for up, read together; an admin's alone, as set_thumb is.
    [Function(maas.Data.AnswerThumbs.ListFunctionName)]
    public Task<IActionResult> ListThumbsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + maas.Data.AnswerThumbs.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, maas.Data.AnswerThumbs.ListFunctionName, _tools.ListThumbsAsync, context.CancellationToken, adminOnly: true);
}
