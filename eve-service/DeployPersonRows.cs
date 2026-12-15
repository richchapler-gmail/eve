using System.Diagnostics;

namespace maas.Service;

// Deploy All's rows only a person can run, the app registration, the users group, GitHub's identity and its grants and the keys, run as the owner
// signed in to the Azure CLI on this device, since GitHub's identity cannot make itself; it writes its rows to Logs as GitHub's run does.
public sealed class DeployPersonRows(string deployExecutable, string tenantId, string subscriptionId, Func<DateTimeOffset> now) : IServiceJob
{
    // The rows change only when the owner's directory or keys do, so a daily run keeps them true without running them every pass.
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private DateTimeOffset? _lastSucceeded;

    public string Name => "Deploy Person Rows";

    public static bool IsDue(DateTimeOffset? lastSucceeded, DateTimeOffset now) => lastSucceeded is null || now - lastSucceeded.Value >= Interval;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!IsDue(_lastSucceeded, now()))
            return;

        var start = new ProcessStartInfo(deployExecutable, ["person", "none"]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["AZURE_TENANT_ID"] = tenantId;
        start.Environment["AZURE_SUBSCRIPTION_ID"] = subscriptionId;
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{deployExecutable} could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy person exited {process.ExitCode}: {LastLine(await error) ?? LastLine(await output)}");
        _lastSucceeded = now();
    }

    private static string? LastLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}
