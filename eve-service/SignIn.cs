namespace maas.Service;

// The tray's Sign In: the browser sign-in eve-deploy then uses for the person rows and Logs, so a sign-in that expires is renewed from the tray
// and never in a terminal.
public sealed class SignIn(string deployExecutable, string tenantId)
{
    // The words eve-deploy writes when the sign-in it needs is missing or expired.
    public const string NeededText = "Sign In needed";

    public async Task<string?> RunAsync(CancellationToken cancellationToken)
    {
        var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, null, ["sign-in"], cancellationToken);
        if (finished.ExitCode != 0)
            return DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output) ?? $"eve-deploy sign-in exited {finished.ExitCode}";
        return null;
    }

    public static string MenuText(bool needed) => needed ? NeededText : "Sign In";

    public static bool IsNeeded(IEnumerable<JobResult> jobs)
        => jobs.Any(job => !job.Succeeded && job.Detail.Contains(NeededText, StringComparison.Ordinal));
}
