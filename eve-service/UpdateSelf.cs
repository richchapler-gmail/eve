using System.Diagnostics;

namespace maas.Service;

// The service keeps itself on main: when main moves past the commit it was built from, it builds main in a clone of its own beside the install,
// hands the swap to a script that waits for it to exit, and is started again by its own scheduled task. The desktop is no longer needed for it.
public sealed class UpdateSelf(string repository, string installFolder) : IServiceJob
{
    public const string CommitFile = "installed-commit.txt";
    public const string BuildFile = "installed-build.txt";
    public const string TaskName = "eve";

    public string Name => "Update";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        string installed = ReadOr(Path.Combine(installFolder, BuildFile), "unknown");
        string? main = await GitHubMain.CommitAsync(repository, cancellationToken);
        if (main is null)
        {
            ServiceState.SetBuilds(installed, "GitHub could not be read");
            return;
        }
        string? mainBuild = await GitHubMain.BuildAsync(repository, main, cancellationToken);
        if (!IsBehind(ReadOr(Path.Combine(installFolder, CommitFile), string.Empty), main))
        {
            ServiceState.SetBuilds(installed, ServiceState.NothingNewer);
            return;
        }
        ServiceState.SetBuilds(installed, $"Build {mainBuild ?? main[..7]}{ServiceState.Installing}");

        string source = Path.Combine(installFolder, "source");
        if (!Directory.Exists(Path.Combine(source, ".git")))
            await RunAsync("git", installFolder, ["clone", $"https://github.com/{repository}.git", source], cancellationToken);
        else
            await RunAsync("git", source, ["fetch", "origin", "main"], cancellationToken);
        await RunAsync("git", source, ["checkout", "--detach", main], cancellationToken);

        string staging = Path.Combine(installFolder, "staging");
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        foreach (var (project, part) in new[] { ("eve-service", "service"), ("eve-deploy", "deploy") })
            await RunAsync("dotnet", source, ["publish", Path.Combine(source, project, project + ".csproj"), "-c", "Release", "-o", Path.Combine(staging, part), "--disable-build-servers"], cancellationToken);
        string settings = Path.Combine(installFolder, "service", "appsettings.json");
        if (File.Exists(settings))
            File.Copy(settings, Path.Combine(staging, "service", "appsettings.json"), overwrite: true);

        string script = Path.Combine(installFolder, "update-eve-service.cmd");
        await File.WriteAllTextAsync(script, SwapScript(installFolder, Environment.ProcessId, main, mainBuild ?? main[..7]), cancellationToken);
        Process.Start(new ProcessStartInfo("cmd.exe", ["/c", script]) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = installFolder });
        Environment.Exit(0);
    }

    // Behind when main names another commit than the one installed, an unknown install included, since a build the desktop made from a branch
    // is followed by main's.
    public static bool IsBehind(string installedCommit, string mainCommit)
        => !string.Equals(installedCommit.Trim(), mainCommit.Trim(), StringComparison.OrdinalIgnoreCase);

    // Waits for this process to end, swaps the published folders in, records what is installed and starts the new copy itself.
    // See eve-documentation/DECISIONS.md#platform-a-scheduled-task-ignores-a-run-asked-for-by-its-own-child
    public static string SwapScript(string folder, int processId, string commit, string build) => $"""
        @echo off
        :wait
        tasklist /FI "PID eq {processId}" | find "{processId}" >nul && (timeout /t 1 /nobreak >nul & goto wait)
        rmdir /s /q "{folder}\service.old" 2>nul
        move "{folder}\service" "{folder}\service.old" >nul
        move "{folder}\staging\service" "{folder}\service" >nul
        rmdir /s /q "{folder}\deploy" 2>nul
        move "{folder}\staging\deploy" "{folder}\deploy" >nul
        >"{folder}\{CommitFile}" echo {commit}
        >"{folder}\{BuildFile}" echo {build}
        start "" /D "{folder}\service" "{folder}\service\eve-service.exe"
        """;

    private static string ReadOr(string path, string fallback)
        => File.Exists(path) ? File.ReadAllText(path).Trim() : fallback;

    private static async Task RunAsync(string program, string folder, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} could not be started");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{program} {arguments.FirstOrDefault()} exited {process.ExitCode}: {(await error).Trim().Split('\n').LastOrDefault() ?? (await output).Trim()}");
    }
}
