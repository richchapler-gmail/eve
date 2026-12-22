using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace maas.Service;

// The service's loop: a pass over every job, then a wait; each pass's results are kept for the tray and a failure sent to Logs where the device
// names eve-deploy.
public sealed class RunJobs(IEnumerable<IServiceJob> jobs, IEnumerable<SendFailureToLogs> failureLogs, WriteServiceState stateFile, ILogger<RunJobs> logger) : BackgroundService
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
            stateFile.Write(results, DateTimeOffset.UtcNow, message => logger.LogError("Write state failed: {Detail}", message));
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

// Each pass's results written to service-state.json beside the service, where the desktop reads and reports them; a write that fails is logged
// here and the pass goes on, since the file is a report and not a job.
public sealed class WriteServiceState(string path, string build)
{
    public void Write(IReadOnlyList<JobResult> results, DateTimeOffset passAt, Action<string> failed)
    {
        try
        {
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, ServiceStateFile.Write(build, passAt, results.Select(result => new ServiceJobState(result.Name, result.Succeeded, result.Detail))));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            failed(exception.Message);
        }
    }
}
