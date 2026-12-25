using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;


namespace maas.Deploy;

// The installed eve's package, rebuilt from this clone whenever the build number moves, so a merge reaches the installed app at its next launch.
// The work is tools/publish-package.ps1's, so the package is made one way whether Deploy All or a person makes it.
public sealed class DeployDesktopPackage : IDeployStep
{
    public const string StepId = "eve-desktop-package";

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => DesktopPackage.PackageFileName;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(10);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(() => Task.FromResult(
            RepositoryFolder.FindUpward(DesktopPackage.SolutionFileName) is { } root
                ? DesktopPackage.Compare(DesktopPackage.SourceVersion(root), DesktopPackage.PublishedVersion(DesktopPackage.OutputFolder(root)), DesktopPackage.OutputFolder(root))
                : DeployStepPresence.Unknown($"no {DesktopPackage.SolutionFileName} was found above {RepositoryFolder.Searched()}")));

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (RepositoryFolder.FindUpward(DesktopPackage.SolutionFileName) is not { } root)
        {
            string missing = $"No {DesktopPackage.SolutionFileName} was found above {RepositoryFolder.Searched()}, so there is no source to package.";
            log.Error(missing);
            return DeployStepResult.Failed(missing);
        }

        return await DesktopPackage.PublishAsync(root, pull: false, log, cancellationToken);
    }
}

// Where the package goes and which build it holds, apart from the process so a test can drive it.
// What Update follows, chosen by the person on Update: the newest push, the open branch when there is one, or main alone.
public enum UpdateTrack
{
    Latest,
    Main,
}

public static class DesktopPackage
{
    public const string SolutionFileName = "eve.slnx";

    public const string PackageFileName = "maas.msix";

    public const string AppInstallerFileName = "maas.appinstaller";

    // Beside the clone rather than in it or in AppData: a packaged app's writes to AppData land in its own private copy, which App Installer never reads.
    public static string OutputFolder(string repositoryRoot)
        => Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(repositoryRoot)) ?? repositoryRoot, "maas-packages");

    public static string SourceVersion(string repositoryRoot)
        => ManifestVersion(XDocument.Load(Path.Combine(repositoryRoot, "eve-interface", "Package.appxmanifest")));

    // The package's identity, which Windows lists the installed build under.
    public static string IdentityName(string repositoryRoot)
        => XDocument.Load(Path.Combine(repositoryRoot, "eve-interface", "Package.appxmanifest")).Root?.Elements().FirstOrDefault(element => element.Name.LocalName == "Identity")?.Attribute("Name")?.Value
           ?? throw new InvalidOperationException("Package.appxmanifest has no Identity Name.");

    public static string ManifestVersion(XDocument manifest)
        => manifest.Root?.Elements().FirstOrDefault(element => element.Name.LocalName == "Identity")?.Attribute("Version")?.Value
           ?? throw new InvalidOperationException("Package.appxmanifest has no Identity Version.");

    // The build the App Installer file names, or null when there is no package beside it to install.
    public static string? PublishedVersion(string folder)
    {
        string appInstaller = Path.Combine(folder, AppInstallerFileName);
        if (!File.Exists(appInstaller) || !File.Exists(Path.Combine(folder, PackageFileName)))
            return null;

        return XDocument.Load(appInstaller).Root?.Attribute("Version")?.Value;
    }

    // Whether a published build is later than the running one; an unreadable number is never newer, so a damaged file never closes eve.
    public static bool IsNewer(string? published, string running)
        => Version.TryParse(published, out var candidate) && Version.TryParse(running, out var current) && candidate > current;

    public static DeployStepPresence Compare(string source, string? published, string folder)
        => published is null
            ? DeployStepPresence.Missing($"no {PackageFileName} with its {AppInstallerFileName} in {folder}")
            : string.Equals(published, source, StringComparison.Ordinal)
                ? DeployStepPresence.Exists($"{PackageFileName} is build {source}")
                : DeployStepPresence.Missing($"{PackageFileName} is build {published}; the source is build {source}");

    // -NoPrompt because Deploy All runs inside the packaged app, where a certificate made or trusted on its behalf would land in its private copy of the store.
    // -Pull brings the clone up to its upstream first, as eve does on opening, so a push reaches the installed app without anyone pulling by hand.
    // -Track is the person's choice on Update: the newest push, or main alone.
    public static string[] ScriptArguments(string repositoryRoot, bool pull, UpdateTrack track = UpdateTrack.Latest)
        => pull
            ? ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(repositoryRoot, "tools", "publish-package.ps1"), "-NoInstall", "-NoPrompt", "-Pull", "-Track", track == UpdateTrack.Main ? "main" : "latest"]
            : ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(repositoryRoot, "tools", "publish-package.ps1"), "-NoInstall", "-NoPrompt"];

    // A Release build of the WinUI app with packaging is the slowest build in the repository.
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(20);

    // One at a time, since opening eve and Deploy All both publish into the same folder.
    private static readonly SemaphoreSlim OnePublish = new(1, 1);

    // Packages the clone when its build number differs from the published one, pulling first when asked; the script decides whether a pull brought anything.
    public static async Task<DeployStepResult> PublishAsync(string root, bool pull, IDeployStepLog log, CancellationToken cancellationToken, UpdateTrack track = UpdateTrack.Latest)
    {
        await OnePublish.WaitAsync(cancellationToken);
        try
        {
            string folder = OutputFolder(root);
            string? before = PublishedVersion(folder);

            if (!pull && Compare(SourceVersion(root), PublishedVersion(folder), folder).State == DeployStepPresenceState.Exists)
                return DeployStepResult.SkippedAsAlreadyMatched($"{PackageFileName} is already build {SourceVersion(root)}");

            log.Step(pull ? $"Pulling the clone and packaging any newer build into {folder}" : $"Packaging build {SourceVersion(root)} into {folder}");

            var (exitCode, output, stopped) = await RunScriptAsync(root, ScriptArguments(root, pull, track), line => log.Detail(line), BuildTimeout, cancellationToken);
            if (stopped is not null)
            {
                log.Error(stopped);
                return DeployStepResult.Failed(stopped);
            }

            if (exitCode != 0)
            {
                string failed = LastLine(output) ?? $"publish-package.ps1 exited with code {exitCode}.";
                log.Error(failed);
                return DeployStepResult.Failed(failed);
            }

            // Read after the script, since a pull may have moved the source's build number.
            string source = SourceVersion(root);
            string? published = PublishedVersion(folder);
            if (!string.Equals(published, source, StringComparison.Ordinal))
            {
                string unread = $"{AppInstallerFileName} was read back as {published ?? "absent"}, not build {source}.";
                log.Error(unread);
                return DeployStepResult.Failed(unread);
            }

            if (string.Equals(before, source, StringComparison.Ordinal))
                return DeployStepResult.SkippedAsAlreadyMatched($"{PackageFileName} is already build {source}");

            log.Success($"{PackageFileName} is build {source}; eve installs it the next time it opens");
            return DeployStepResult.Ok($"{PackageFileName} is build {source}");
        }
        finally
        {
            OnePublish.Release();
        }
    }

    // publish-package.ps1 run once, each line handed on as it comes; a run stopped by its timeout or the caller says why instead of its exit code.
    private static async Task<(int ExitCode, string Output, string? Stopped)> RunScriptAsync(
        string root, IEnumerable<string> arguments, Action<string> onLine, TimeSpan limit, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("powershell")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = root
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        var output = new StringBuilder();
        void Keep(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            lock (output)
                output.AppendLine(line);
            onLine(line);
        }
        process.OutputDataReceived += (_, e) => Keep(e.Data);
        process.ErrorDataReceived += (_, e) => Keep(e.Data);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, $"PowerShell could not be started: {ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // A script that will not stop changes nothing about how this run has already ended.
            }
            return (-1, output.ToString(), cancellationToken.IsCancellationRequested
                ? "Packaging eve was cancelled."
                : StoppedAtItsLimit(limit, output.ToString()));
        }
        return (process.ExitCode, output.ToString(), null);
    }

    // The last thing the script said tells a build that hung from a fetch that did, which the limit alone never does.
    public static string StoppedAtItsLimit(TimeSpan limit, string output)
        => $"publish-package.ps1 did not finish within {(limit.TotalMinutes == 1 ? "a minute" : $"{limit.TotalMinutes:N0} minutes")} and was stopped"
            + (LastLine(output) is { } last ? $", the last it said: {last}" : ".");

    // A look for a newer build is a fetch and one file read, so it is given a minute, not a build's twenty.
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromMinutes(1);

    // The build Update would install and the branch it comes from, without pulling or building; a look that fails says why in Problem.
    public static async Task<UpdateOffer> CheckAsync(string root, UpdateTrack track, CancellationToken cancellationToken)
    {
        string[] arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root, "tools", "publish-package.ps1"), "-Check", "-Track", track == UpdateTrack.Main ? "main" : "latest"];
        var (exitCode, output, stopped) = await RunScriptAsync(root, arguments, _ => { }, CheckTimeout, cancellationToken);
        if (stopped is not null)
            return new UpdateOffer(null, null, stopped);
        return exitCode == 0 && UpdateOffer.Read(output) is { } offer
            ? offer
            : new UpdateOffer(null, null, LastLine(output) ?? $"publish-package.ps1 -Check exited with code {exitCode}.");
    }

    // The offered branch's CHANGELOG as the look just fetched it, without moving the clone; null when git cannot read it.
    public static async Task<string?> ReadOfferedChangelogAsync(string root, string branch, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("git", ["-C", root, "show", $"origin/{branch}:eve-documentation/CHANGELOG.md"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return null;
            string text = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0 ? text : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    // publish-package.ps1's lines for a pull it did not make, each said in yellow there and here what Update says instead of "current".
    public static bool HeldBack(string line)
        => line.Contains("not pulled", StringComparison.Ordinal) || line.Contains("could not move", StringComparison.Ordinal) || line.Contains("could not fast-forward", StringComparison.Ordinal);

    // The line that says why: MSBuild's first error when the build failed, otherwise the last line that is not a tool's copyright banner.
    public static string? LastLine(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        return lines.FirstOrDefault(line => line.Contains(": error ", StringComparison.Ordinal))
            ?? lines.LastOrDefault(line => !line.StartsWith("Copyright (C) Microsoft", StringComparison.Ordinal) && !line.StartsWith("Visual Studio Locator", StringComparison.Ordinal));
    }
}

// What a look for a newer build found: the build and branch on offer, or why none could be read.
public sealed record UpdateOffer(string? Build, string? Branch, string? Problem)
{
    private static readonly System.Text.RegularExpressions.Regex Available = new(@"^available (\S+) on (\S+)$", System.Text.RegularExpressions.RegexOptions.Multiline);

    // publish-package.ps1 -Check's one line, "available <build> on <branch>", or null when it said nothing of the kind.
    public static UpdateOffer? Read(string output)
        => Available.Match(output.Replace("\r", string.Empty)) is { Success: true } match ? new UpdateOffer(match.Groups[1].Value, match.Groups[2].Value, null) : null;
}
