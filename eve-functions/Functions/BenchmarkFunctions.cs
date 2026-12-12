using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// list_benchmarks', get_questions', get_question_sets', set_contest's and add_question_set_version's HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the
// benchmark tools are.
public sealed class BenchmarkFunctions
{
    private readonly BenchmarkTools _benchmarks;
    private readonly FunctionSettings _settings;
    private readonly ILogger<BenchmarkFunctions> _log;

    public BenchmarkFunctions(BenchmarkTools benchmarks, FunctionSettings settings, ILogger<BenchmarkFunctions> log)
    {
        _benchmarks = benchmarks;
        _settings = settings;
        _log = log;
    }

    [Function(BenchmarkAnswer.ListFunctionName)]
    public Task<IActionResult> ListAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + BenchmarkAnswer.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, BenchmarkAnswer.ListFunctionName, _benchmarks.ListAsync, context.CancellationToken, adminOnly: true);

    [Function(BenchmarkAnswer.GetQuestionsFunctionName)]
    public Task<IActionResult> GetQuestionsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + BenchmarkAnswer.GetQuestionsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, BenchmarkAnswer.GetQuestionsFunctionName, _benchmarks.GetQuestionsAsync, context.CancellationToken, adminOnly: true);

    [Function(BenchmarkAnswer.GetQuestionSetsFunctionName)]
    public Task<IActionResult> GetQuestionSetsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + BenchmarkAnswer.GetQuestionSetsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, BenchmarkAnswer.GetQuestionSetsFunctionName, _benchmarks.GetQuestionSetsAsync, context.CancellationToken, adminOnly: true);

    [Function(BenchmarkAnswer.SetContestFunctionName)]
    public Task<IActionResult> SetContestAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + BenchmarkAnswer.SetContestFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, BenchmarkAnswer.SetContestFunctionName, _benchmarks.SetContestAsync, context.CancellationToken, adminOnly: true);

    [Function(BenchmarkAnswer.AddQuestionSetVersionFunctionName)]
    public Task<IActionResult> AddQuestionSetVersionAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + BenchmarkAnswer.AddQuestionSetVersionFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, BenchmarkAnswer.AddQuestionSetVersionFunctionName, _benchmarks.AddQuestionSetVersionAsync, context.CancellationToken, adminOnly: true);
}
