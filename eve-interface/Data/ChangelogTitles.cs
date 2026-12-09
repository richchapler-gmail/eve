using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// What an offered build brings, read from CHANGELOG's headings: the title of every entry newer than the build running, newest first, so the
// Update bar says what pressing it does.
public static partial class ChangelogTitles
{
    [GeneratedRegex(@"^### \d{4}-\d{2}-\d{2} · Build (?<build>[\d.]+) · (?<title>.+)$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    public static IReadOnlyList<string> Since(string? changelog, string runningBuild)
    {
        if (string.IsNullOrWhiteSpace(changelog) || !Version.TryParse(runningBuild, out var running))
            return [];
        return Heading().Matches(changelog)
            .Where(match => Version.TryParse(match.Groups["build"].Value, out var build) && build > running)
            .Select(match => match.Groups["title"].Value.Trim())
            .ToList();
    }
}
