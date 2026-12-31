namespace maas.Service;

// A job's failure written to eve's Logs as an ERROR row, Type service, by the way this device logs, so eve and the web
// read the whole reason; written when it first appears or its reason changes, not on every pass it repeats.
public sealed class SendFailureToLogs(Func<string, CancellationToken, Task<bool>> send)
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

            if (await send(Message(result), cancellationToken))
                _written[result.Name] = result.Detail;
        }
    }

    // A failure is new when nothing was written for the job since it last succeeded, or the reason differs from the one written.
    public static bool IsNew(string? writtenReason, JobResult result)
        => !result.Succeeded && !string.Equals(writtenReason, result.Detail, StringComparison.Ordinal);

    public static string Message(JobResult result) => $"{result.Name} failed: {result.Detail}";
}
