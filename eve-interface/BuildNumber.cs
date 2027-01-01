using System;
using System.Collections.Generic;
using System.Linq;

namespace maas;

// The build number is the package version, read as version.year.monthday.hhmm: version 1, then the date and minute the round's branch was cut.
// A plain static class so the test project can link it; reading the version off the package stays in MainWindow.
public static class BuildNumber
{
    // Labelled, at the header's upper right under who is signed in; the window title stays "eve".
    public static string Text(ushort major, ushort minor, ushort build, ushort revision)
        => $"{major}.{minor}.{build}.{revision}";

    public const string WhatsNewResource = "eve.WhatsNew.txt";

    // The releases shown, newest first, and the most changes listed under each.
    public const int WhatsNewReleases = 10;
    public const int WhatsNewCount = 10;

    // The last releases, newest first, each headed by its build number and date with its changes as bullets, read from the two marked logs
    // git gave when the app was built: "@M" a manifest change, with its Version line in the diff under it, and "@C" each commit and its
    // subject, its message beneath it where the log holds one; a release is the commits from one manifest change back to the one before. A change to the build's notes alone is nothing to
    // try and is left out. Empty when the build was made without git.
    public static IReadOnlyList<WhatsNewRelease> WhatsNew(string? log)
    {
        var builds = new List<(string Hash, DateTimeOffset? At, string Build)>();
        var commits = new List<(string Hash, string Subject, List<string> Beneath)>();
        foreach (string raw in (log ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.TrimEnd('\r');
            string[] parts = line.Split('\t');
            if (line.StartsWith("@M", StringComparison.Ordinal) && parts.Length >= 3)
                builds.Add((parts[1].Trim(), DateTimeOffset.TryParse(parts[2].Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : null, string.Empty));
            else if (line.StartsWith("@C", StringComparison.Ordinal) && parts.Length >= 3)
                commits.Add((parts[1].Trim(), string.Join("\t", parts.Skip(2)).Trim(), []));
            else if (commits.Count > 0)
                commits[^1].Beneath.Add(line);
            else if (builds.Count > 0 && builds[^1].Build.Length == 0 && line.StartsWith('+')
                && VersionLine.Match(line) is { Success: true } version)
                builds[^1] = builds[^1] with { Build = version.Groups[1].Value };
        }

        // A change lands as its work and its build stamp, and is stamped again when main moves, so one title is one line, under its newest build.
        var saidAs = commits.ToLookup(commit => Title(commit.Subject));
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var releases = new List<WhatsNewRelease>();
        for (int index = 0; index < builds.Count && releases.Count < WhatsNewReleases; index++)
        {
            int from = index == 0 ? 0 : commits.FindIndex(commit => commit.Hash == builds[index].Hash);
            int until = index + 1 < builds.Count ? commits.FindIndex(commit => commit.Hash == builds[index + 1].Hash) : commits.Count;
            if (from < 0 || until < 0 || until < from)
                break;
            var titles = commits.Skip(from).Take(until - from)
                .Where(commit => commit.Subject.Length > 0 && !commit.Subject.StartsWith("BACKLOG", StringComparison.Ordinal) && !GitComplaint(commit.Subject))
                .Select(commit => Title(commit.Subject)).Where(listed.Add).ToArray().Take(WhatsNewCount).ToArray();
            if (titles.Length == 0)
                continue;
            var changes = titles.Select(title => "• " + title).ToArray();
            var notes = titles.Select(title => saidAs[title].Select(commit => ChangeNote.Read(title, commit.Beneath)).Aggregate((newer, older) => newer.FilledFrom(older))).ToArray();
            var pullRequests = titles.SelectMany(title => saidAs[title]).Select(commit => PullRequestTag.Match(commit.Subject)).Where(tag => tag.Success).Select(tag => tag.Groups[1].Value).Distinct();
            releases.Add(new WhatsNewRelease(builds[index].Build.Length > 0 ? builds[index].Build : "unknown build", builds[index].At, changes) { PullRequests = string.Join(", ", pullRequests), Notes = notes });
        }
        return releases;
    }

    // A commit's subject names its build, before or after its words, which the release's heading already shows, and ends with its pull request.
    private static readonly System.Text.RegularExpressions.Regex BuildTag = new(@"^Build [0-9.]+:\s*|\s*\(build [0-9.]+\)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex PullRequestTag = new(@"\s*\((#\d+)\)\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string Title(string subject) => PullRequestTag.Replace(BuildTag.Replace(subject, string.Empty), string.Empty);

    private static readonly System.Text.RegularExpressions.Regex VersionLine = new("Version=\"([0-9.]+)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // git's own complaint, which the build captures with its log, is not a change to try.
    private static bool GitComplaint(string line)
        => line.StartsWith("fatal:", StringComparison.Ordinal) || line.StartsWith("error:", StringComparison.Ordinal) || line.StartsWith("warning:", StringComparison.Ordinal);
}

// One release in What's New: its build number, when it was made and its changes as bullets.
public sealed record WhatsNewRelease(string Build, DateTimeOffset? At, IReadOnlyList<string> Changes)
{
    // The pull requests it came from, "#561", shown once beside the build rather than in each change; empty when no change names one.
    public string PullRequests { get; init; } = "";

    // The same changes, each with who made it and what it is about, for its icon.
    public IReadOnlyList<ChangeNote> Notes { get; init; } = [];

    public string Heading => PullRequests.Length == 0 ? $"Build {Build}" : $"Build {Build} · {PullRequests}";

    // As a person writes it, "December 10, 2026 2:35pm Central", on this machine's clock and named by its zone.
    public string When => At is { } at ? Written(at, TimeZoneInfo.Local) : "time unknown";

    public static string Written(DateTimeOffset at, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone);
        string name = zone.IsDaylightSavingTime(local) ? zone.DaylightName : zone.StandardName;
        name = name.Replace(" Standard Time", string.Empty, StringComparison.Ordinal).Replace(" Daylight Time", string.Empty, StringComparison.Ordinal);
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        return $"{local.ToString("MMMM d, yyyy h:mm", invariant)}{local.ToString("tt", invariant).ToLowerInvariant()} {name}";
    }
}
