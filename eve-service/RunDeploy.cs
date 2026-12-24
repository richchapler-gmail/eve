using System.Diagnostics;

namespace maas.Service;

// eve-deploy run by the service with the device's tenant and subscription, as the person rows, a failure sent to Logs and the tray's Sign In each do.
public static class RunDeploy
{
    public sealed record Finished(int ExitCode, string Output, string Error);

    public static async Task<Finished> RunAsync(string deployExecutable, string tenantId, string? subscriptionId, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        using var process = Process.Start(StartInfo(deployExecutable, tenantId, subscriptionId, arguments)) ?? throw new InvalidOperationException($"{deployExecutable} could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return new Finished(process.ExitCode, await output, await error);
    }

    // One INFO row of Type service written to eve's Logs.
    public static async Task SendInfoAsync(string deployExecutable, string tenantId, string subscriptionId, string message, CancellationToken cancellationToken)
    {
        var finished = await RunAsync(deployExecutable, tenantId, subscriptionId, ["service-info", message], cancellationToken);
        if (finished.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy service-info exited {finished.ExitCode}: {DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output)}");
    }

    // It runs in its own folder: in the service's it found the service's appsettings.json, which names no instance, before its source's, and aimed
    // every row at a resource group that does not exist.
    public static ProcessStartInfo StartInfo(string deployExecutable, string tenantId, string? subscriptionId, IEnumerable<string> arguments)
    {
        // No window: eve-deploy is a console program, and started from the tray's WinExe without this it opens a terminal on the owner's screen.
        var start = new ProcessStartInfo(deployExecutable, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(deployExecutable) ?? string.Empty };
        start.Environment["AZURE_TENANT_ID"] = tenantId;
        if (subscriptionId is not null)
            start.Environment["AZURE_SUBSCRIPTION_ID"] = subscriptionId;
        return start;
    }
}
