namespace maas.Service;

// The service's start written once to eve's Logs, Type service, with its build, the build a self-update replaced and the jobs this device
// registered, since a service that only reports failures cannot be told from one that never started or never updated.
public sealed class SendStartToLogs(string deployExecutable, string tenantId, string subscriptionId, string build, string updatedFromFile, IReadOnlyList<string> jobs) : IServiceJob
{
    private bool _sent;

    public string Name => "Send Start to Logs";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (_sent)
            return;
        string? updatedFrom = File.Exists(updatedFromFile) ? File.ReadAllText(updatedFromFile) : null;
        var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["service-info", Message(build, updatedFrom, jobs)], cancellationToken);
        if (finished.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy service-info exited {finished.ExitCode}: {DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output)}");
        // Removed once written, so a later start by hand or at sign-in is not read as another update.
        if (updatedFrom is not null)
            File.Delete(updatedFromFile);
        _sent = true;
    }

    // By the status standard: one colon, details a list by commas.
    public static string Message(string build, string? updatedFrom, IReadOnlyList<string> jobs)
        => $"eve-service started: build {Known(build)}{(updatedFrom is null ? "" : $", updated from {Known(updatedFrom)}")}, jobs {(jobs.Count == 0 ? "none" : string.Join(", ", jobs))}";

    private static string Known(string build) => string.IsNullOrWhiteSpace(build) ? "unknown" : build.Trim();
}
