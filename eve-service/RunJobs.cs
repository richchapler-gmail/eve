using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace maas.Service;

// The service's loop: a pass over every job, then a wait; each pass's results are kept for the tray and a failure sent to Logs where the device
// names eve-deploy.
public sealed class RunJobs(IEnumerable<IServiceJob> jobs, IEnumerable<SendFailureToLogs> failureLogs, ILogger<RunJobs> logger) : BackgroundService
{
    public static readonly TimeSpan PassInterval = TimeSpan.FromMinutes(5);

    // Pressed in the tray, a pass runs now rather than at the end of the wait.
    public static void RunNow() => Wake.Release();

    private static readonly SemaphoreSlim Wake = new(0);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var results = await RunPass.RunAsync(jobs, stoppingToken);
            ServiceState.Record(results);
            foreach (var result in results)
            {
                if (result.Succeeded)
                    logger.LogInformation("{Job}: done", result.Name);
                else
                    logger.LogError("{Job}: failed: {Detail}", result.Name, result.Detail);
            }
            foreach (var failureLog in failureLogs)
            {
                try { await failureLog.SendAsync(results, stoppingToken); }
                catch (Exception exception) when (exception is not OperationCanceledException) { logger.LogError("Send to Logs failed: {Detail}", exception.Message); }
            }
            await Wake.WaitAsync(PassInterval, stoppingToken);
        }
    }
}
