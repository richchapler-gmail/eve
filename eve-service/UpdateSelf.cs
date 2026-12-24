using System.Diagnostics;

namespace maas.Service;

// The service keeps itself on main: when main moves past the commit it was built from and that commit passed, it builds main in a clone of its own beside the install,
// hands the swap to a script that waits for it to exit, and is started again by its own scheduled task. The desktop is no longer needed for it.
public sealed class UpdateSelf(string repository, string installFolder, Func<string?>? held = null) : IServiceJob
{
    public const string CommitFile = "installed-commit.txt";
    public const string BuildFile = "installed-build.txt";
    public const string FailureFile = "update-failed.txt";
    // The build a swap replaced, left for the new copy's start row and removed once that row is written.
    public const string UpdatedFromFile = "updated-from.txt";
    public const string TaskName = "eve";
    // Windows can hold a just-ended process's folder a moment after its id leaves tasklist, so the move aside is tried for a minute.
    public const int MoveAsideTries = 30;

    public string Name => DeviceJobs.Update;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (TakeLastFailure(installFolder) is { } failure)
            throw new InvalidOperationException($"the last update stopped: {failure}");
        string installed = ReadOr(Path.Combine(installFolder, BuildFile), "unknown");
        if (IsHeld(installed))
            return;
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
        // Only a commit whose build and test and deploy both succeeded is run, since publishing it runs its build targets on this device.
        switch (GitHubMain.Verdict(await GitHubMain.CheckRunsAsync(repository, main, cancellationToken)))
        {
            case MainVerdict.Waiting:
                ServiceState.SetBuilds(installed, $"Build {mainBuild ?? main[..7]}{ServiceState.WaitingForChecks}");
                return;
            case MainVerdict.Failed:
                ServiceState.SetBuilds(installed, $"Build {mainBuild ?? main[..7]}{ServiceState.FailedChecks}");
                return;
        }
        // Asked again right before main's code runs here, in its build and in the swap, since a stop can come during either wait.
        if (IsHeld(installed))
            return;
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

        if (IsHeld(installed))
            return;
        string script = Path.Combine(installFolder, "update-eve-service.cmd");
        await File.WriteAllTextAsync(script, SwapScript(installFolder, Environment.ProcessId, main, mainBuild ?? main[..7], installed), cancellationToken);
        Process.Start(new ProcessStartInfo("cmd.exe", ["/c", script]) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = installFolder });
        Environment.Exit(0);
    }

    // Whether the device says not to update now, which is then what it shows in place of main's build.
    private bool IsHeld(string installed)
    {
        if (held?.Invoke() is not { } reason)
            return false;
        ServiceState.SetBuilds(installed, reason);
        return true;
    }

    // Behind when main names another commit than the one installed, an unknown install included, since a build the desktop made from a branch
    // is followed by main's.
    public static bool IsBehind(string installedCommit, string mainCommit)
        => !string.Equals(installedCommit.Trim(), mainCommit.Trim(), StringComparison.OrdinalIgnoreCase);

    // Waits for this process to end, swaps the published folders in, records what is installed and starts the new copy itself. A move that fails,
    // or one that lands inside a folder it could not clear, records nothing and leaves a reason, so the next pass reports it and builds again.
    // See platform-a-scheduled-task-ignores-a-run-asked-for-by-its-own-child
    public static string SwapScript(string folder, int processId, string commit, string build, string fromBuild) => $"""
        @echo off
        :wait
        tasklist /FI "PID eq {processId}" | find "{processId}" >nul && (timeout /t 1 /nobreak >nul & goto wait)
        del "{folder}\{FailureFile}" 2>nul
        rmdir /s /q "{folder}\service.old" 2>nul
        if exist "{folder}\service.old" (>"{folder}\{FailureFile}" echo service.old could not be cleared & goto start)
        set tries=0
        :moveaside
        move "{folder}\service" "{folder}\service.old" >nul 2>nul && goto movedaside
        set /a tries+=1
        if %tries% lss {MoveAsideTries} (timeout /t 2 /nobreak >nul & goto moveaside)
        >"{folder}\{FailureFile}" echo the running service folder could not be moved aside in {MoveAsideTries} tries over a minute & goto start
        :movedaside
        move "{folder}\staging\service" "{folder}\service" >nul || (move "{folder}\service.old" "{folder}\service" >nul & >"{folder}\{FailureFile}" echo the new service could not be moved in & goto start)
        rmdir /s /q "{folder}\deploy" 2>nul
        if exist "{folder}\deploy" (>"{folder}\{FailureFile}" echo the deploy folder could not be cleared & goto start)
        move "{folder}\staging\deploy" "{folder}\deploy" >nul || (>"{folder}\{FailureFile}" echo the new eve-deploy could not be moved in & goto start)
        >"{folder}\{CommitFile}" echo {commit}
        >"{folder}\{BuildFile}" echo {build}
        >"{folder}\{UpdatedFromFile}" echo {fromBuild}
        :start
        start "" /D "{folder}\service" "{folder}\service\eve-service.exe"
        """;

    // The reason the last swap left, taken once: read and removed, so it is reported on one pass and the next builds again.
    public static string? TakeLastFailure(string folder)
    {
        string path = Path.Combine(folder, FailureFile);
        if (!File.Exists(path))
            return null;
        string reason = File.ReadAllText(path).Trim();
        File.Delete(path);
        return reason.Length > 0 ? reason : "no reason was written";
    }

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
