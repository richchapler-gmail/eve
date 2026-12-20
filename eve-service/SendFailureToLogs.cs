using System.Diagnostics;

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

            // No window, as for the person rows: eve-deploy is a console program started from the tray's WinExe.
            var start = new ProcessStartInfo(deployExecutable, ["service-failure", Message(result)]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            start.Environment["AZURE_TENANT_ID"] = tenantId;
            start.Environment["AZURE_SUBSCRIPTION_ID"] = subscriptionId;
            using var process = Process.Start(start) ?? throw new InvalidOperationException($"{deployExecutable} could not be started.");
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(output, error);
            if (process.ExitCode == 0)
                _written[result.Name] = result.Detail;
        }
    }

    // A failure is new when nothing was written for the job since it last succeeded, or the reason differs from the one written.
    public static bool IsNew(string? writtenReason, JobResult result)
        => !result.Succeeded && !string.Equals(writtenReason, result.Detail, StringComparison.Ordinal);

    public static string Message(JobResult result) => $"{result.Name} failed: {result.Detail}";
}
