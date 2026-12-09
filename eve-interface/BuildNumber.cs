namespace maas;

// The build number is the package version, read as version.year.monthday.hhmm: version 1, then the date and minute the round's branch was cut.
// A plain static class so the test project can link it; reading the version off the package stays in MainWindow.
public static class BuildNumber
{
    // Labelled, at the header's upper right under who is signed in; the window title stays "eve".
    public static string Text(ushort major, ushort minor, ushort build, ushort revision)
        => $"Build: {major}.{minor}.{build}.{revision}";
}
