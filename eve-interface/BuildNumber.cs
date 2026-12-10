namespace maas;

// The build number is the package version, read as version.year.monthday.hhmm: version 1, then the date and minute the round's branch was cut.
// A plain static class so the test project can link it; reading the version off the package stays in MainWindow.
public static class BuildNumber
{
    // Labelled, at the header's upper right under who is signed in; the window title stays "eve".
    public static string Text(ushort major, ushort minor, ushort build, ushort revision)
        => $"Build: {major}.{minor}.{build}.{revision}";

    public const string WhatsNewResource = "eve.WhatsNew.txt";

    // The build's newest changes, a line each, newest first, as git's log gave them when it was built, so the owner knows what to try;
    // null when the build was made without git.
    public static string? WhatsNew(string? log)
    {
        var lines = (log ?? string.Empty).Split('\n', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? null : "What's new\n" + string.Join("\n", lines);
    }
}
