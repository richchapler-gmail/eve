using System.Diagnostics;

namespace maas.Service;

// Deploy All's rows only a person can run, the app registration, the users group, GitHub's identity and its grants and the keys, run as the owner
// signed in to the Azure CLI on this device, since GitHub's identity cannot make itself; it writes its rows to Logs as GitHub's run does.
// It runs when GitHub does, on a new commit to main and nightly, so these rows deploy with the rest.
public sealed class DeployPersonRows(string deployExecutable, string tenantId, string subscriptionId, string repository, Func<DateTimeOffset> now) : IServiceJob
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private DateTimeOffset? _lastSucceeded;
    private string? _lastCommit;

    public string Name => "Deploy Person Rows";

    // Due on main's first commit since the last run, or a day after it, as GitHub's deploy runs on a merge and at night.
    public static bool IsDue(string? lastCommit, string? mainCommit, DateTimeOffset? lastSucceeded, DateTimeOffset now)
        => lastSucceeded is null || now - lastSucceeded.Value >= Interval || (mainCommit is not null && mainCommit != lastCommit);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        string? mainCommit = await GitHubMain.CommitAsync(repository, cancellationToken);
        if (!IsDue(_lastCommit, mainCommit, _lastSucceeded, now()))
            return;

        // No window: eve-deploy is a console program, and started from the tray's WinExe without this it opens a terminal on the owner's screen.
        var start = new ProcessStartInfo(deployExecutable, ["person", "none"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.Environment["AZURE_TENANT_ID"] = tenantId;
        start.Environment["AZURE_SUBSCRIPTION_ID"] = subscriptionId;
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{deployExecutable} could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy person exited {process.ExitCode}: {Reason(await error) ?? Reason(await output)}");
        _lastSucceeded = now();
        _lastCommit = mainCommit;
    }

    // A crash ends its output with a stack trace, so the line that says why is the exception's own, not the last.
    public static string? Reason(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.FirstOrDefault(line => line.StartsWith("Unhandled exception.", StringComparison.Ordinal)) is { } crash
            ? crash["Unhandled exception.".Length..].Trim()
            : lines.LastOrDefault(line => !line.StartsWith("at ", StringComparison.Ordinal)) ?? lines.LastOrDefault();
    }
}
