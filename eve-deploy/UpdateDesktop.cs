using System.Diagnostics;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// The desktop's own Update, the same pull, package and App Installer file, run by eve-service while the desktop is closed, so a newer build,
// a branch under test included, is installed without anyone opening eve; the desktop open updates itself.
public static class UpdateDesktop
{
    public static async Task<int> RunAsync()
    {
        string installFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) ?? AppContext.BaseDirectory;
        var (root, problem) = FindClone(installFolder, Directory.GetDirectories, folder => File.Exists(Path.Combine(folder, DesktopPackage.SolutionFileName)));
        if (root is null)
        {
            Console.Error.WriteLine(problem);
            return 1;
        }

        var published = await DesktopPackage.PublishAsync(root, pull: true, new ConsoleLog(), CancellationToken.None);
        if (!published.Succeeded)
        {
            Console.Error.WriteLine(published.Summary);
            return 1;
        }

        string folder = DesktopPackage.OutputFolder(root);
        string? build = DesktopPackage.PublishedVersion(folder);
        var installedLook = await PowerShellAsync($"(Get-AppxPackage -Name {Quoted(DesktopPackage.IdentityName(root))}).Version");
        string installed = installedLook.Output.Trim();
        // Nothing installed is never older, so a device without the desktop is never given one.
        if (!DesktopPackage.IsNewer(build, installed))
        {
            Console.WriteLine($"Desktop: build {(installed.Length > 0 ? installed : "none installed")} is current");
            return 0;
        }

        var added = await PowerShellAsync($"Add-AppxPackage -AppInstallerFile {Quoted(Path.Combine(folder, DesktopPackage.AppInstallerFileName))} -ForceTargetApplicationShutdown");
        if (added.ExitCode != 0)
        {
            Console.Error.WriteLine($"Desktop: build {build} did not install: {DesktopPackage.LastLine(added.Output) ?? $"Add-AppxPackage exited {added.ExitCode}"}");
            return 1;
        }
        Console.WriteLine($"Desktop: build {build} is installed");
        return 0;
    }

    // The clone eve-installed sits beside, the one folder beside it holding the solution; eve-installed's own source clone is inside it, not beside.
    public static (string? Root, string? Problem) FindClone(string installFolder, Func<string, IEnumerable<string>> childFolders, Func<string, bool> holdsSolution)
    {
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installFolder)) ?? installFolder;
        var clones = childFolders(parent).Where(holdsSolution).ToList();
        return clones.Count switch
        {
            1 => (clones[0], null),
            0 => (null, $"Desktop: no clone holding {DesktopPackage.SolutionFileName} is beside {installFolder}"),
            _ => (null, $"Desktop: more than one clone is beside {installFolder}: {string.Join(", ", clones.Select(clone => Path.GetFileName(clone)))}")
        };
    }

    // A single-quoted PowerShell string, its own quotes doubled.
    public static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

    private static async Task<(int ExitCode, string Output)> PowerShellAsync(string command)
    {
        var start = new ProcessStartInfo("powershell", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("powershell could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    private sealed class ConsoleLog : IDeployStepLog
    {
        public void Step(string message) => Console.WriteLine(message);
        public void Detail(string message) => Console.WriteLine(message);
        public void Success(string message) => Console.WriteLine(message);
        public void Error(string message) => Console.Error.WriteLine(message);
    }
}
