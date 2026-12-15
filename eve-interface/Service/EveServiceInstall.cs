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
public static partial class EveServiceInstall
{
    public const string TaskName = "eve";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eve");

    public static string ServiceExecutable => Path.Combine(Folder, "service", "eve-service.exe");

    public static string DeployExecutable => Path.Combine(Folder, "deploy", "eve-deploy.exe");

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
    public static string Settings(string deployExecutable, string tenantId, string subscriptionId, string repository)
        => new JsonObject
        {
            ["Eve"] = new JsonObject
            {
                ["DeployExecutable"] = deployExecutable,
                ["TenantId"] = tenantId,
                ["SubscriptionId"] = subscriptionId,
                ["Repository"] = repository
            }
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    // Publishes both, writes the settings, stops the copy running, swaps the folders and starts the new one; returns what happened in one line.
    public static async Task<string> InstallAsync(string root, string tenantId, string subscriptionId, CancellationToken cancellationToken)
    {
        string? repository = RepositoryFromRemote((await RunAsync("git", root, ["remote", "get-url", "origin"], cancellationToken)).Output);
        if (repository is null)
            throw new InvalidOperationException("the clone's origin is not a GitHub repository");

        string staging = Path.Combine(Folder, "staging");
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        foreach (var (project, folder) in new[] { ("eve-service", "service"), ("eve-deploy", "deploy") })
        {
            var published = await RunAsync("dotnet", root, ["publish", Path.Combine(root, project, project + ".csproj"), "-c", "Release", "-o", Path.Combine(staging, folder)], cancellationToken);
            if (published.ExitCode != 0)
                throw new InvalidOperationException($"dotnet publish {project} exited {published.ExitCode}");
        }
        await File.WriteAllTextAsync(Path.Combine(staging, "service", "appsettings.json"), Settings(DeployExecutable, tenantId, subscriptionId, repository), cancellationToken);

        await RunAsync("schtasks", root, ["/End", "/TN", TaskName], cancellationToken);
        foreach (var running in Process.GetProcessesByName("eve-service"))
        {
            try { running.Kill(entireProcessTree: true); running.WaitForExit(10_000); } catch (InvalidOperationException) { } finally { running.Dispose(); }
        }
        foreach (string folder in new[] { "service", "deploy" })
        {
            string target = Path.Combine(Folder, folder);
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
            Directory.Move(Path.Combine(staging, folder), target);
        }

        var created = await RunAsync("schtasks", root, ["/Create", "/F", "/TN", TaskName, "/SC", "ONLOGON", "/RL", "LIMITED", "/TR", $"\"{ServiceExecutable}\""], cancellationToken);
        if (created.ExitCode != 0)
            throw new InvalidOperationException($"schtasks could not register {TaskName}: {created.Output.Trim()}");
        var started = await RunAsync("schtasks", root, ["/Run", "/TN", TaskName], cancellationToken);
        if (started.ExitCode != 0)
            throw new InvalidOperationException($"schtasks could not start {TaskName}: {started.Output.Trim()}");
        return $"eve-service installed in {Folder}, started at sign-in as this account, following {repository}";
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
