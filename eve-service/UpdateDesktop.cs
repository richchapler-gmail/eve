using System.Diagnostics;

namespace maas.Service;

// The desktop kept current while it is closed, with the build it would take itself, a branch under test included; open, it updates itself,
// so the service leaves it alone then rather than closing it.
public sealed class UpdateDesktop(string deployExecutable, string tenantId, Func<bool> desktopOpen) : IServiceJob
{
    public const string DesktopProcess = "eve-interface";

    public string Name => "Update Desktop";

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
    }
}
