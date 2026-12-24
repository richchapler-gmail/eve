using System.Diagnostics;

namespace maas.Service;

// A script that only reads the device, run by Windows' own PowerShell with no window, and what it wrote.
public static class RunPowerShell
{
    public static async Task<string> ReadAsync(string script, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script])
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("powershell.exe could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        // Read too, since a script that fills the error stream waits for ever on a reader that never comes.
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        await error;
        return await output;
    }
}
