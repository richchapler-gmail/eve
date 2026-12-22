using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Service;

// What the tray's panel needs the owner to do: its words and the one button that does it.
public sealed record PanelNeed(string Text, string Button);

// One build on main as the panel's What's New lists it.
public sealed record PanelRelease(string Title, string Build, DateTimeOffset When);

// What the tray's panel shows, kept apart from the window that draws it so each line is checked without a screen.
public static class PanelContent
{
    public const string SignInButton = "Sign In";
    public const string CopyErrorButton = "Copy Error";
    public const int MostReleases = 10;

    private static readonly Regex BuildTag = new(@"\s*\(build (?<build>[0-9.]+)\)", RegexOptions.Compiled);
    private static readonly Regex PullRequestTag = new(@"\s*\(#\d+\)\s*$", RegexOptions.Compiled);

    // The hover's words, then when the service last looked at main, by the status standard, one colon a part: "eve 1.2026.1222.448 | Current:
    // checked 5:20", or "eve 1.2026.1222.448 | Update: 1.2026.1222.526, checked 5:20".
    public static string StatusLine(string installed, string available, DateTimeOffset? checkedAt)
    {
        string status = ServiceState.Status(installed, available);
        if (checkedAt is not { } at)
            return status;
        string last = status[(status.LastIndexOf(" | ", StringComparison.Ordinal) + 1)..];
        return $"{status}{(last.Contains(':') ? "," : ":")} checked {at.ToString("h:mm", CultureInfo.InvariantCulture)}";
    }

    // A sign-in comes first, since every job behind it fails until it is done; then the first job that failed, copied whole for whoever fixes it.
    public static PanelNeed? Need(IReadOnlyList<JobResult> jobs)
    {
        if (SignIn.IsNeeded(jobs))
            return new PanelNeed("Sign in: the service's sign-in expired", SignInButton);
        return jobs.FirstOrDefault(job => !job.Succeeded) is { } failed ? new PanelNeed($"{failed.Name} failed", CopyErrorButton) : null;
    }

    // main's commits as GitHub's API lists them, each a build when its message names one, its title the first line without the build and pull request tags.
    public static IReadOnlyList<PanelRelease> Releases(string? commitsJson)
    {
        if (string.IsNullOrWhiteSpace(commitsJson) || JsonNode.Parse(commitsJson) is not JsonArray commits)
            return [];
        var releases = new List<PanelRelease>();
        foreach (var commit in commits.OfType<JsonObject>())
        {
            string first = (commit["commit"]?["message"]?.ToString() ?? string.Empty).Split('\n')[0].Trim();
            var build = BuildTag.Match(first);
            if (!build.Success
                || !DateTimeOffset.TryParse(commit["commit"]?["committer"]?["date"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                continue;
            string title = PullRequestTag.Replace(BuildTag.Replace(first, string.Empty), string.Empty).Trim();
            releases.Add(new PanelRelease(title, build.Groups["build"].Value, when));
            if (releases.Count == MostReleases)
                break;
        }
        return releases;
    }
}
