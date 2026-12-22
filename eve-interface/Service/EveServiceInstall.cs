using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Service;

// eve-service on this device, put in place by the desktop as an update is: published from the clone with eve-deploy beside it, started at the
// owner's sign-in as his own account, since its job signs in through his Azure CLI, and published again whenever the running build moves.
// eve-documentation/DECISIONS.md#platform-a-packaged-app-cannot-install-into-appdata-or-register-an-any-user-logon-task
public static partial class EveServiceInstall
{
    public const string TaskName = "eve";

    // Beside the clone, as maas-packages is, since what the packaged desktop writes under AppData only it can see.
    public static string Folder(string root)
        => Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root)) ?? root, "eve-installed");

    public static string ServiceExecutable(string root) => Path.Combine(Folder(root), "service", "eve-service.exe");

    // Where the service writes each pass's results, beside its folders so a swap of them on update keeps it.
    public static string StatePath(string root) => Path.Combine(Folder(root), ServiceStateFile.FileName);

    public static string DeployExecutable(string root) => Path.Combine(Folder(root), "deploy", "eve-deploy.exe");

    // The task as Task Scheduler's XML: started at this account's own sign-in, as it at the lowest rights, never stopped for time or battery.
    // A logon trigger naming no account is any user's and needs an administrator; naming this one does not.
    public static string TaskXml(string account, string executable)
    {
        string Escape(string text) => System.Security.SecurityElement.Escape(text) ?? string.Empty;
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{Escape(account)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{Escape(account)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>
              <Actions Context="Author"><Exec><Command>{Escape(executable)}</Command><WorkingDirectory>{Escape(Path.GetDirectoryName(executable) ?? string.Empty)}</WorkingDirectory></Exec></Actions>
            </Task>
            """;
    }

    // owner/name from the clone's origin, HTTPS or SSH, so the service follows the repository the desktop updates from.
    public static string? RepositoryFromRemote(string? remote)
    {
        if (string.IsNullOrWhiteSpace(remote))
            return null;
        var match = GitHubRemote().Match(remote.Trim());
        return match.Success ? $"{match.Groups["owner"].Value}/{match.Groups["name"].Value}" : null;
    }

    [GeneratedRegex(@"github\.com[:/](?<owner>[^/\s]+)/(?<name>[^/\s]+?)(\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRemote();

    // The service's own appsettings.json: what DeployPersonRows needs to register, written on this device only and never tracked.
    public static string Settings(string deployExecutable, string tenantId, string subscriptionId, string repository, string webInterface = "", string desktopApp = "")
        => new JsonObject
        {
            ["Eve"] = new JsonObject
            {
                ["DeployExecutable"] = deployExecutable,
                ["TenantId"] = tenantId,
                ["SubscriptionId"] = subscriptionId,
                ["Repository"] = repository,
                ["WebInterface"] = webInterface,
                ["DesktopApp"] = desktopApp
            }
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    // Publishes both, writes the settings, stops the copy running, swaps the folders and starts the new one; returns what happened in one line.
    public static async Task<string> InstallAsync(string root, string tenantId, string subscriptionId, CancellationToken cancellationToken, string webInterface = "", string build = "", string desktopApp = "")
    {
        string? repository = RepositoryFromRemote((await RunAsync("git", root, ["remote", "get-url", "origin"], cancellationToken)).Output);
        if (repository is null)
            throw new InvalidOperationException("the clone's origin is not a GitHub repository");

        string folder = Folder(root);
        string staging = Path.Combine(folder, "staging");
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        foreach (var (project, part) in new[] { ("eve-service", "service"), ("eve-deploy", "deploy") })
        {
            var published = await RunAsync("dotnet", root, ["publish", Path.Combine(root, project, project + ".csproj"), "-c", "Release", "-o", Path.Combine(staging, part)], cancellationToken);
            if (published.ExitCode != 0)
                throw new InvalidOperationException($"dotnet publish {project} exited {published.ExitCode}");
        }
        await File.WriteAllTextAsync(Path.Combine(staging, "service", "appsettings.json"), Settings(DeployExecutable(root), tenantId, subscriptionId, repository, webInterface, desktopApp), cancellationToken);

        await RunAsync("schtasks", root, ["/End", "/TN", TaskName], cancellationToken);
        foreach (var running in Process.GetProcessesByName("eve-service"))
        {
            try { running.Kill(entireProcessTree: true); running.WaitForExit(10_000); } catch (InvalidOperationException) { } finally { running.Dispose(); }
        }
        foreach (string part in new[] { "service", "deploy" })
        {
            string target = Path.Combine(folder, part);
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            Directory.Move(Path.Combine(staging, part), target);
        }

        // What the service updates itself from: the clone's commit and the build it is, so it moves to main's when main moves on.
        await File.WriteAllTextAsync(Path.Combine(folder, "installed-commit.txt"), (await RunAsync("git", root, ["rev-parse", "HEAD"], cancellationToken)).Output.Trim(), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "installed-build.txt"), build, cancellationToken);

        string taskFile = Path.Combine(folder, "eve-task.xml");
        await File.WriteAllTextAsync(taskFile, TaskXml($"{Environment.UserDomainName}\\{Environment.UserName}", ServiceExecutable(root)), System.Text.Encoding.Unicode, cancellationToken);
        var created = await RunAsync("schtasks", root, ["/Create", "/F", "/TN", TaskName, "/XML", taskFile], cancellationToken);
        if (created.ExitCode != 0)
            throw new InvalidOperationException($"schtasks could not register {TaskName}: {created.Output.Trim()}");
        var started = await RunAsync("schtasks", root, ["/Run", "/TN", TaskName], cancellationToken);
        if (started.ExitCode != 0)
            throw new InvalidOperationException($"schtasks could not start {TaskName}: {started.Output.Trim()}");
        return $"eve-service installed in {folder}, started at sign-in as this account, following {repository}";
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string program, string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} could not be started");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await output + await error);
    }
}
