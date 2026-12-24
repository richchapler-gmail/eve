using System.Diagnostics;
using System.Text.RegularExpressions;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// The build and What's New the web interface's header and panel show, read from the checkout eve-deploy runs in, as the desktop's build reads
// them from its own: the manifest's version, and the same two git logs BuildNumber.WhatsNew parses. Nothing when there is no checkout or no git.
public static partial class ReleaseNotes
{
    public static string? Build(string? root)
    {
        string manifest = root is null ? string.Empty : Path.Combine(root, "eve-interface", "Package.appxmanifest");
        return File.Exists(manifest) && IdentityVersion().Match(File.ReadAllText(manifest)) is { Success: true } version ? version.Groups[1].Value : null;
    }

    public static IReadOnlyList<WhatsNewRelease> WhatsNew(string? root)
    {
        if (root is null)
            return [];
        string folder = Path.Combine(root, "eve-interface");
        string builds = Git(folder, "log", "--no-merges", "-n", "11", "--format=@M%x09%H%x09%cI", "--unified=0", "-p", "--", "Package.appxmanifest");
        string commits = Git(folder, "log", "--no-merges", "-n", "150", "--format=@C%x09%H%x09%s%n%b");
        return builds.Length == 0 || commits.Length == 0 ? [] : BuildNumber.WhatsNew(builds + "\n" + commits);
    }

    public static string? Root() => RepositoryFolder.FindUpward(DesktopPackage.SolutionFileName);

    private static string Git(string folder, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null)
                return string.Empty;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : string.Empty;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }

    [GeneratedRegex("<Identity[^>]*\\sVersion=\"([0-9.]+)\"")]
    private static partial Regex IdentityVersion();
}
