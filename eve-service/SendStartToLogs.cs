namespace maas.Service;

// The service's start written once to eve's Logs, Type service, with its build and the jobs this device registered, since a service whose person
// rows never ran left no row at all and could not be told from one that never started.
public sealed class SendStartToLogs(string deployExecutable, string tenantId, string subscriptionId, string build, IReadOnlyList<string> jobs) : IServiceJob
{
    private bool _sent;

    public string Name => "Send Start to Logs";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (_sent)
            return;
        var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["service-started", Message(build, jobs)], cancellationToken);
        if (finished.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy service-started exited {finished.ExitCode}: {DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output)}");
        _sent = true;
    }

    // By the status standard: one colon, details a list by commas.
    public static string Message(string build, IReadOnlyList<string> jobs)
        => $"eve-service started: build {(string.IsNullOrWhiteSpace(build) ? "unknown" : build.Trim())}, jobs {(jobs.Count == 0 ? "none" : string.Join(", ", jobs))}";
}
