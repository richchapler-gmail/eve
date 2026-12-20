namespace maas.Service;

// A job's failure written to eve's Logs as an ERROR row, Type service, through eve-deploy signed in as the person rows are, so eve and the web
// read the whole reason; written when it first appears or its reason changes, not on every pass it repeats.
public sealed class SendFailureToLogs(string deployExecutable, string tenantId, string subscriptionId)
{
    private readonly Dictionary<string, string> _written = new(StringComparer.Ordinal);

    public async Task SendAsync(IReadOnlyList<JobResult> results, CancellationToken cancellationToken)
    {
        foreach (var result in results)
        {
            if (result.Succeeded)
            {
                _written.Remove(result.Name);
                continue;
            }
            if (!IsNew(_written.GetValueOrDefault(result.Name), result))
                continue;

            var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["service-failure", Message(result)], cancellationToken);
            if (finished.ExitCode == 0)
                _written[result.Name] = result.Detail;
        }
    }

    // A failure is new when nothing was written for the job since it last succeeded, or the reason differs from the one written.
    public static bool IsNew(string? writtenReason, JobResult result)
        => !result.Succeeded && !string.Equals(writtenReason, result.Detail, StringComparison.Ordinal);

    public static string Message(JobResult result) => $"{result.Name} failed: {result.Detail}";
}
