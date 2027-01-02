using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// get_prompts', set_prompt's and try_prompts' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as every setting is.
// set_prompt from a chat saves new words the person has just said yes to or pe has passed, and refuses others; the rest waits for a press on the web page:
// decision-a-wording-settled-in-a-chat-is-saved-without-a-press, decision-a-prompts-words-are-saved-on-pes-review
public sealed class PromptFunctions
{
    private readonly PromptTools _prompts;
    private readonly TryPrompts _try;
    private readonly OwnerPress _press;
    private readonly FunctionSettings _settings;
    private readonly ILogger<PromptFunctions> _log;

    public PromptFunctions(PromptTools prompts, TryPrompts tryPrompts, OwnerPress press, FunctionSettings settings, ILogger<PromptFunctions> log)
    {
        _prompts = prompts;
        _try = tryPrompts;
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
        => AnswerHttpInvoke.RunPageAsync(request, _settings, _log, PromptTable.SetFunctionName, _press.WorkOf(PromptTable.SetFunctionName), (body, token) => _prompts.SetFromChatAsync(_press, body, token), context.CancellationToken);

    [Function(PromptTrial.FunctionName)]
    public Task<IActionResult> TryAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PromptTrial.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PromptTrial.FunctionName, _try.RunAsync, context.CancellationToken, adminOnly: true);
}
