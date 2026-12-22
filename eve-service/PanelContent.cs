using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Service;

// One failed job as the panel's Errors lists it: its name and the reason it gave.
public sealed record PanelError(string Name, string Reason);

// One build on main as the panel's What's New lists it.
public sealed record PanelRelease(string Title, string Build, DateTimeOffset When);

// What the tray's panel shows, kept apart from the window that draws it so each line is checked without a screen.
public static class PanelContent
{
    public const int MostReleases = 10;

    private static readonly Regex BuildTag = new(@"\s*\(build (?<build>[0-9.]+)\)", RegexOptions.Compiled);
    private static readonly Regex PullRequestTag = new(@"\s*\(#\d+\)\s*$", RegexOptions.Compiled);

    // Whether eve is current, the build itself standing above it: "Up to date", "Updating: 1.2026.1222.526", or why neither is known.
    public static string Status(string available)
        => available == ServiceState.NothingNewer ? "Up to date"
            : available.StartsWith("Build ", StringComparison.Ordinal) ? "Updating: " + available["Build ".Length..].Replace(ServiceState.Installing, string.Empty, StringComparison.Ordinal)
            : available.Length > 0 ? char.ToUpperInvariant(available[0]) + available[1..] : "Not looked yet";

    // Every failed job, a missing sign-in first, since each job behind it fails until it is done.
    public static IReadOnlyList<PanelError> Errors(IReadOnlyList<JobResult> jobs)
        => jobs.Where(job => !job.Succeeded).OrderBy(job => SignIn.IsNeeded([job]) ? 0 : 1).Select(job => new PanelError(job.Name, job.Detail.Trim())).ToArray();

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
