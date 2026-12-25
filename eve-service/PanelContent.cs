using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Service;

// One cause as the panel's Errors lists it: the jobs it stopped and the reason in plain words; Copy Error holds the whole of it.
public sealed record PanelError(string Name, string Reason);

// One build on main as the panel's What's New lists it.
public sealed record PanelRelease(ChangeNote Note, string Build, DateTimeOffset When);

// The panel's tabs, in the order they stand.
public enum PanelTab { WhatsNew, Approvals, Errors }

// What the tray's panel shows, kept apart from the window that draws it so each line is checked without a screen.
public static class PanelContent
{
    public const int MostReleases = 10;

    private static readonly Regex BuildTag = new(@"\s*\(build (?<build>[0-9.]+)\)", RegexOptions.Compiled);
    private static readonly Regex PullRequestTag = new(@"\s*\(#\d+\)\s*$", RegexOptions.Compiled);
    private const string MergedPullRequest = "Merge pull request #";

    private static readonly Regex ExitCode = new(@"^eve-deploy [\w-]+ exited -?\d+: ", RegexOptions.Compiled);
    private static readonly Regex ExceptionName = new(@"^(?:\w+\.)*\w+Exception(?: \([^)]*\))?: ", RegexOptions.Compiled);
    private static readonly Regex FirstSentence = new(@"^.+?[.!?](?=\s+[A-Z])", RegexOptions.Compiled | RegexOptions.Singleline);

    // Whether eve is current, the build itself standing above it: "Up to date, checked 11:08 AM", "Updating: 1.2026.1222.526", a newer build not
    // yet passed, or why neither is known.
    public static string Status(string available, DateTimeOffset? lookedAt = null)
        => available == ServiceState.NothingNewer ? "Up to date" + (lookedAt is { } at ? $", checked {Clock(at)}" : string.Empty)
            : available.StartsWith("Build ", StringComparison.Ordinal) && available.EndsWith(ServiceState.WaitingForChecks, StringComparison.Ordinal) ? "Waiting on checks: " + available["Build ".Length..^ServiceState.WaitingForChecks.Length]
            : available.StartsWith("Build ", StringComparison.Ordinal) && available.EndsWith(ServiceState.FailedChecks, StringComparison.Ordinal) ? "Checks failed: " + available["Build ".Length..^ServiceState.FailedChecks.Length]
            : available.StartsWith("Build ", StringComparison.Ordinal) ? "Updating: " + available["Build ".Length..].Replace(ServiceState.Installing, string.Empty, StringComparison.Ordinal)
            : available.Length > 0 ? char.ToUpperInvariant(available[0]) + available[1..] : "Not looked yet";

    public static string Build(string installed) => $"Build: {installed}";

    // When the build running was installed, unknown where no install wrote one.
    public static string LastUpdated(DateTimeOffset? installedAt, DateTimeOffset now) => $"Last Updated: {(installedAt is { } at ? When(at, now) : "unknown")}";

    // The wheel's hover: what a press does and what the last look found, or that it is looking.
    public static string CheckHover(bool checking, string available, DateTimeOffset? lookedAt)
        => checking ? "Checking" : $"Check for Updates | {Status(available, lookedAt)}";

    // A tab that lists what waits on someone is named with how many.
    public static string Tab(string name, int count) => $"{name} ({count})";

    // Which tab the panel opens on: what is broken, then what waits on him, then the news.
    public static PanelTab Opening(int errors, int approvals) => errors > 0 ? PanelTab.Errors : approvals > 0 ? PanelTab.Approvals : PanelTab.WhatsNew;

    // The other way to answer, for a question he would rather talk through.
    public const string HowToAnswer = "Or answer eve in any chat";

    // What stands beside a question's buttons while his answer is on its way.
    public static string Saving(bool yes) => $"Saving: {(yes ? "Yes" : "No")}";

    // A press is taken only once the questions have stood still this long, since a list drawn again under the pointer puts another question's
    // button beneath it.
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);
    public static bool TakesPress(DateTimeOffset drawn, DateTimeOffset now) => now - drawn >= Settle;

    // A newer build not running yet, first in What's New with what happens next; null when there is none.
    public static (string Title, string Detail, bool Failed)? Newer(string available)
    {
        if (!available.StartsWith("Build ", StringComparison.Ordinal))
            return null;
        bool failed = available.EndsWith(ServiceState.FailedChecks, StringComparison.Ordinal);
        string next = failed ? "eve stays on the build above until a newer one passes"
            : available.EndsWith(ServiceState.WaitingForChecks, StringComparison.Ordinal) ? "Installs by itself once they pass"
            : "Installs by itself in a few minutes";
        return (Status(available), next, failed);
    }

    // Each cause once, however many jobs it stopped, a missing sign-in first, since each job behind it fails until it is done.
    public static IReadOnlyList<PanelError> Errors(IReadOnlyList<JobResult> jobs)
        => jobs.Where(job => !job.Succeeded).OrderBy(job => SignIn.IsNeeded([job]) ? 0 : 1).GroupBy(job => Plain(job.Detail), StringComparer.Ordinal)
            .Select(cause => new PanelError(string.Join(", ", cause.Select(job => job.Name)), cause.Key)).ToArray();

    // A failure in words a person reads at a glance: no exit code, no exception's name, and its first sentence alone.
    public static string Plain(string detail)
    {
        if (detail.Contains(SignIn.NeededText, StringComparison.Ordinal))
            return "Microsoft needs you to sign in again.";
        string text = ExceptionName.Replace(ExitCode.Replace(detail.Trim(), string.Empty), string.Empty).Trim();
        return FirstSentence.Match(text) is { Success: true } first ? first.Value : text;
    }

    // What happens next, so a reader knows whether it is theirs to act on.
    public static string Next(bool signInNeeded, TimeSpan passInterval)
        => signInNeeded ? "Press Sign In to continue" : $"eve tries again every {passInterval.TotalMinutes.ToString("0", CultureInfo.InvariantCulture)} minutes";

    // When a build came out as a person says it: the time alone today, Yesterday, else the day.
    public static string When(DateTimeOffset when, DateTimeOffset now)
        => (now.Date - when.Date).Days switch
        {
            0 => Clock(when),
            1 => "Yesterday, " + Clock(when),
            _ => $"{when.ToString("MMMM d", CultureInfo.InvariantCulture)}, {Clock(when)}",
        };

    private static string Clock(DateTimeOffset at) => at.ToString("h:mm tt", CultureInfo.InvariantCulture);

    // main's commits as GitHub's API lists them, a release for each pull request merged, squashed with its number after the title or merged with
    // the title beneath; the commits made along the way on a merged branch are not releases.
    public static IReadOnlyList<PanelRelease> Releases(string? commitsJson)
    {
        if (string.IsNullOrWhiteSpace(commitsJson) || JsonNode.Parse(commitsJson) is not JsonArray commits)
            return [];
        var releases = new List<PanelRelease>();
        foreach (var commit in commits.OfType<JsonObject>())
        {
            string[] lines = (commit["commit"]?["message"]?.ToString() ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string first = lines.FirstOrDefault() ?? string.Empty;
            if (first.StartsWith(MergedPullRequest, StringComparison.Ordinal))
                first = lines.ElementAtOrDefault(1) ?? string.Empty;
            else if (!PullRequestTag.IsMatch(first))
                continue;
            var build = BuildTag.Match(first);
            // A title that leaves out its build is still a change that went live, so it is listed without one.
            if (!DateTimeOffset.TryParse(commit["commit"]?["committer"]?["date"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
                continue;
            string title = PullRequestTag.Replace(BuildTag.Replace(first, string.Empty), string.Empty).Trim();
            releases.Add(new PanelRelease(ChangeNote.Read(title, lines.Select(ChangeNote.AboutOf).LastOrDefault(about => about is not null)), build.Groups["build"].Value, when));
            if (releases.Count == MostReleases)
                break;
        }
        return releases;
    }
}
