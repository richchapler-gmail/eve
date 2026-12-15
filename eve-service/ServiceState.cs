namespace maas.Service;

// What the tray and its window show: the build running, the one on main, and how each job last went; written by the jobs, read by the tray.
public static class ServiceState
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JobResult> Results = new(StringComparer.Ordinal);

    public static string Installed { get; private set; } = "unknown";
    public static string Available { get; private set; } = "not looked yet";
    public static DateTimeOffset? LastPass { get; private set; }

    public static void SetBuilds(string installed, string available)
    {
        lock (Gate)
        {
            Installed = installed;
            Available = available;
        }
    }

    public static void Record(IEnumerable<JobResult> results, DateTimeOffset at)
    {
        lock (Gate)
        {
            foreach (var result in results)
                Results[result.Name] = result;
            LastPass = at;
        }
    }

    public static IReadOnlyList<JobResult> Jobs()
    {
        lock (Gate)
            return Results.Values.OrderBy(result => result.Name, StringComparer.Ordinal).ToArray();
    }
}
