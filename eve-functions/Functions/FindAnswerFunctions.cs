using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// find_answer's and get_questions_asked's HTTP entry points, on the routes Eve MCP's tools call; anonymous at the host because Easy Auth validates the token and CheckCaller refuses the rest; an admin's alone, as the queue and Decisions are.
public sealed class FindAnswerFunctions
{
    private readonly FindAnswer _findAnswer;
    private readonly FunctionSettings _settings;
    private readonly ILogger<FindAnswerFunctions> _log;

    public FindAnswerFunctions(FindAnswer findAnswer, FunctionSettings settings, ILogger<FindAnswerFunctions> log)
    {
        _findAnswer = findAnswer;
        _settings = settings;
        _log = log;
    }

    [Function(EarlierAnswers.FunctionName)]
    public Task<IActionResult> FindAnswerAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + EarlierAnswers.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EarlierAnswers.FunctionName,
            (body, token) => _findAnswer.FindAsync(body, token),
            context.CancellationToken,
            adminOnly: true);

    [Function(EarlierAnswers.AskedFunctionName)]
    public Task<IActionResult> GetQuestionsAskedAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + EarlierAnswers.AskedFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, EarlierAnswers.AskedFunctionName, _findAnswer.AskedAsync, context.CancellationToken, adminOnly: true);
}
