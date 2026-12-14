using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace maas.Gateway;

// The service's loop: a pass over every job, then a wait; no job is registered yet, so a pass does nothing until the first one moves here.
public sealed class RunJobs(IEnumerable<IGatewayJob> jobs, ILogger<RunJobs> logger) : BackgroundService
{
    public static readonly TimeSpan PassInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var result in await RunPass.RunAsync(jobs, stoppingToken))
            {
                if (result.Succeeded)
                    logger.LogInformation("{Job}: done", result.Name);
                else
                    logger.LogError("{Job}: failed: {Detail}", result.Name, result.Detail);
            }
            await Task.Delay(PassInterval, stoppingToken);
        }
    }
}
