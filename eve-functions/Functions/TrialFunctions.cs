using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Providers;

namespace maas.Functions;

// The trial's HTTP entry points, called by the trial pipeline as the factory's identity: evaluate-start-trial until the trial is ready, then evaluate-run-step once per step.
// decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
public sealed class TrialFunctions
{
    private readonly TrialEntryPoints _entryPoints;
    private readonly FunctionSettings _settings;
    private readonly ILogger<TrialFunctions> _log;

    public TrialFunctions(TrialEntryPoints entryPoints, FunctionSettings settings, ILogger<TrialFunctions> log)
    {
        _entryPoints = entryPoints;
        _settings = settings;
        _log = log;
    }

    public const string StartTrialFunctionName = FunctionAppRoutes.EvaluateItem + "-" + FunctionAppRoutes.StartTrialFunction;

    [Function(StartTrialFunctionName)]
    [Description("Private, run by Data Factory: readies a trial and says when it may start.")]
    public Task<IActionResult> StartTrialAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.EvaluateItem + "/functions/" + FunctionAppRoutes.StartTrialFunction + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, StartTrialFunctionName,
            (body, token) => _entryPoints.StartTrialAsync(body, token),
            context.CancellationToken);

    public const string RunStepFunctionName = FunctionAppRoutes.EvaluateItem + "-" + FunctionAppRoutes.RunStepFunction;

    // One step of the trial, or, when its steps have run out, its finish and the hand-on to the next trial, so the pipeline only loops.
    [Function(RunStepFunctionName)]
    [Description("Private, run by Data Factory: one step of a trial, or its finish once its steps run out.")]
    public Task<IActionResult> RunStepAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.EvaluateItem + "/functions/" + FunctionAppRoutes.RunStepFunction + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, RunStepFunctionName,
            (body, token) => _entryPoints.RunStepAsync(body, token),
            context.CancellationToken);
}
