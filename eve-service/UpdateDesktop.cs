using System.Diagnostics;

namespace maas.Service;

// The desktop kept current with main while it is closed, never a branch nobody merged; open, it updates itself, a branch under test included,
// so the service leaves it alone then rather than closing it. A build it installs is written to Logs, since a pass that succeeds is otherwise silent.
public sealed class UpdateDesktop(string deployExecutable, string tenantId, string subscriptionId, Func<bool> desktopOpen) : IServiceJob
{
    public const string DesktopProcess = "eve-interface";
    // The line eve-deploy update-desktop prints when it installed a newer build, the rest of it the row's detail.
    public const string UpdatedPrefix = "Desktop updated: ";

    public string Name => DeviceJobs.UpdateDesktop;

    public static bool IsDesktopOpen()
    {
        var running = Process.GetProcessesByName(DesktopProcess);
        foreach (var process in running)
            process.Dispose();
        return running.Length > 0;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (desktopOpen())
            return;
        var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, null, ["update-desktop"], cancellationToken);
        if (finished.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy update-desktop exited {finished.ExitCode}: {DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output)}");
        if (Updated(finished.Output) is { } updated)
            await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["service-info", updated], cancellationToken);
    }

    // The update line from eve-deploy's output, or null when the desktop was already current.
    public static string? Updated(string output)
        => output.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith(UpdatedPrefix, StringComparison.Ordinal));
}
