using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// run_waiting_jobs' HTTP entry point, called every five minutes by Data Factory's wake pipeline as the factory's identity; an admin's or eve's own alone.
public sealed class WaitingJobsFunctions
{
    private readonly RunWaitingJobs _jobs;
    private readonly FunctionSettings _settings;
    private readonly ILogger<WaitingJobsFunctions> _log;

    public WaitingJobsFunctions(RunWaitingJobs jobs, FunctionSettings settings, ILogger<WaitingJobsFunctions> log)
    {
        _jobs = jobs;
        _settings = settings;
        _log = log;
    }

    [Function(RunWaitingJobs.FunctionName)]
    [Description("Private, run by Data Factory every five minutes: wakes Data Explorer, then does what waits for a manager whose job runs here.")]
    public Task<IActionResult> RunAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + RunWaitingJobs.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, RunWaitingJobs.FunctionName, _jobs.RunAsync, context.CancellationToken, adminOnly: true);
}
