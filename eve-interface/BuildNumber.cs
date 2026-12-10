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
        => $"Build: {major}.{minor}.{build}.{revision}";

    public const string WhatsNewResource = "eve.WhatsNew.txt";

    // The most changes listed, newest first; enough to cover the pushes since the last Update.
    public const int WhatsNewCount = 10;

    // The build's newest changes as bullets, from the subjects git's log gave when it was built, so the owner knows what to try; a change to
    // the build's notes alone is nothing to try and is left out. Empty when the build was made without git.
    public static IReadOnlyList<string> WhatsNew(string? log)
        => (log ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("BACKLOG", StringComparison.Ordinal) && !GitComplaint(line))
            .Take(WhatsNewCount)
            .Select(line => "• " + line)
            .ToArray();

    // git's own complaint, which the build captures with its log, is not a change to try.
    private static bool GitComplaint(string line)
        => line.StartsWith("fatal:", StringComparison.Ordinal) || line.StartsWith("error:", StringComparison.Ordinal) || line.StartsWith("warning:", StringComparison.Ordinal);
}
