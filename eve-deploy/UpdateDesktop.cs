using System.Diagnostics;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// The desktop's own Update, the same pull, package and App Installer file, run by eve-service while the desktop is closed, so main's newer build
// is installed without anyone opening eve; the desktop open updates itself and alone may offer a branch under test.
public static class UpdateDesktop
{
    // Main alone, since unattended a branch nobody merged would be built and installed as the owner, with his Azure sign-in in the same account.
    public static readonly UpdateTrack Track = UpdateTrack.Main;

    public static async Task<int> RunAsync()
    {
        var (root, problem) = OwnersClone();
        if (root is null)
        {
            Console.Error.WriteLine(problem);
            return 1;
        }

        var clock = Stopwatch.StartNew();
        var published = await DesktopPackage.PublishAsync(root, pull: true, new ConsoleLog(), CancellationToken.None, Track);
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
        Console.WriteLine(UpdatedLine(build, installed, clock.Elapsed));
        return 0;
    }

    // The service writes this line to Logs as it stands, so it keeps the status standard; the time shows an update slowing before it meets its limit.
    public static string UpdatedLine(string? build, string installed, TimeSpan elapsed)
        => $"Desktop updated: build {build}, was {(installed.Length > 0 ? installed : "none")}, elapsed {maas.Data.ElapsedClock.Text(elapsed)}";

    // The owner's own clone, beside the folder this eve-deploy is installed in; the desktop is built from it and his settings file is in it.
    public static (string? Root, string? Problem) OwnersClone()
    {
        string installFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) ?? AppContext.BaseDirectory;
        string? repository = RepositoryOf(Path.Combine(installFolder, "source"));
        return FindClone(installFolder, Directory.GetDirectories,
            folder => File.Exists(Path.Combine(folder, DesktopPackage.SolutionFileName)) && IsOf(repository, RepositoryOf(folder)), repository?.Split('/')[^1]);
    }

    // The clone eve-installed sits beside, the one folder beside it holding the solution; eve-installed's own source clone is inside it, not beside.
    // Two clones of the same repository, a working one and an archive, are told apart by the one named for the repository.
    public static (string? Root, string? Problem) FindClone(string installFolder, Func<string, IEnumerable<string>> childFolders, Func<string, bool> holdsSolution, string? repositoryName = null)
    {
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installFolder)) ?? installFolder;
        var clones = childFolders(parent).Where(holdsSolution).ToList();
        if (clones.Count > 1 && repositoryName is not null && clones.Where(clone => string.Equals(Path.GetFileName(clone), repositoryName, StringComparison.OrdinalIgnoreCase)).ToList() is [string named])
            return (named, null);
        return clones.Count switch
        {
            1 => (clones[0], null),
            0 => (null, $"Desktop: no clone holding {DesktopPackage.SolutionFileName} is beside {installFolder}"),
            _ => (null, $"Desktop: more than one clone is beside {installFolder}: {string.Join(", ", clones.Select(clone => Path.GetFileName(clone)))}")
        };
    }

    // A clone beside the install counts only when it follows the repository the service follows, so an archive clone of an older repository
    // that also holds the solution is not a second choice; with the service's own clone unread, any clone counts.
    public static bool IsOf(string? followed, string? clone)
        => followed is null || string.Equals(followed, clone, StringComparison.OrdinalIgnoreCase);

    // owner/name of a clone's origin, read from its git config; null when it has none on GitHub.
    private static string? RepositoryOf(string folder)
    {
        string config = Path.Combine(folder, ".git", "config");
        return File.Exists(config) ? DeployGitHubDeployIdentity.RepositoryFromRemote(DeployGitHubDeployIdentity.RemoteInConfig(File.ReadAllText(config))) : null;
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
