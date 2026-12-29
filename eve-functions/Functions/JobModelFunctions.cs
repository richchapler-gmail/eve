using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// get_models', set_model's and get_prompts' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as every setting is.
public sealed class JobModelFunctions
{
    private readonly JobModelTools _models;
    private readonly FunctionSettings _settings;
    private readonly ILogger<JobModelFunctions> _log;

    public JobModelFunctions(JobModelTools models, FunctionSettings settings, ILogger<JobModelFunctions> log)
    {
        _models = models;
        _settings = settings;
        _log = log;
    }

    [Function(JobModels.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + JobModels.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, JobModels.GetFunctionName, _models.GetAsync, context.CancellationToken, adminOnly: true);

    [Function(JobModels.SetFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + JobModels.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, JobModels.SetFunctionName, _models.SetAsync, context.CancellationToken, adminOnly: true);

    [Function(JobModels.PromptsFunctionName)]
    public Task<IActionResult> GetPromptsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + JobModels.PromptsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, JobModels.PromptsFunctionName, _models.GetPromptsAsync, context.CancellationToken, adminOnly: true);
}
