using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_instructions', set_instruction's, get_enrich_settings' and set_enrich_settings' HTTP entry points, on the routes Eve MCP's tools call;
// an admin's alone, as the desktop's Configure is; and get_assistant_name's and set_assistant_name's, anyone's for their own name.
public sealed class ConfigureFunctions
{
    private readonly ConfigureTools _configure;
    private readonly FunctionSettings _settings;
    private readonly ILogger<ConfigureFunctions> _log;

    public ConfigureFunctions(ConfigureTools configure, FunctionSettings settings, ILogger<ConfigureFunctions> log)
    {
        _configure = configure;
        _settings = settings;
        _log = log;
    }

    [Function(ConfigureAnswer.GetInstructionsFunctionName)]
    public Task<IActionResult> GetInstructionsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ConfigureAnswer.GetInstructionsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ConfigureAnswer.GetInstructionsFunctionName, _configure.GetInstructionsAsync, context.CancellationToken, adminOnly: true);

    [Function(ConfigureAnswer.SetInstructionFunctionName)]
    public Task<IActionResult> SetInstructionAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ConfigureAnswer.SetInstructionFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ConfigureAnswer.SetInstructionFunctionName, _configure.SetInstructionAsync, context.CancellationToken, adminOnly: true);

    [Function(ConfigureAnswer.GetEnrichSettingsFunctionName)]
    public Task<IActionResult> GetEnrichSettingsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ConfigureAnswer.GetEnrichSettingsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ConfigureAnswer.GetEnrichSettingsFunctionName, _configure.GetEnrichSettingsAsync, context.CancellationToken, adminOnly: true);

    [Function(ConfigureAnswer.SetEnrichSettingsFunctionName)]
    public Task<IActionResult> SetEnrichSettingsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ConfigureAnswer.SetEnrichSettingsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ConfigureAnswer.SetEnrichSettingsFunctionName, _configure.SetEnrichSettingsAsync, context.CancellationToken, adminOnly: true);

    [Function(AssistantNames.GetFunctionName)]
    public Task<IActionResult> GetAssistantNameAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + AssistantNames.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, AssistantNames.GetFunctionName, _configure.GetAssistantNameAsync, context.CancellationToken, adminOnly: false);

    [Function(AssistantNames.SetFunctionName)]
    public Task<IActionResult> SetAssistantNameAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + AssistantNames.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, AssistantNames.SetFunctionName, _configure.SetAssistantNameAsync, context.CancellationToken, adminOnly: false);
}
