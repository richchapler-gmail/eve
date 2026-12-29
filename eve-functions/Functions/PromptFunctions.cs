using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// get_prompts' and set_prompt's HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as every setting is.
// set_prompt from a chat only asks: a press on the web page changes a prompt.
public sealed class PromptFunctions
{
    private readonly PromptTools _prompts;
    private readonly OwnerPress _press;
    private readonly FunctionSettings _settings;
    private readonly ILogger<PromptFunctions> _log;

    public PromptFunctions(PromptTools prompts, OwnerPress press, FunctionSettings settings, ILogger<PromptFunctions> log)
    {
        _prompts = prompts;
        _press = press;
        _settings = settings;
        _log = log;
    }

    [Function(PromptTable.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PromptTable.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PromptTable.GetFunctionName, _prompts.GetAsync, context.CancellationToken, adminOnly: true);

    [Function(PromptTable.SetFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PromptTable.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPressedAsync(request, _settings, _log, _press, PromptTable.SetFunctionName, context.CancellationToken);
}
