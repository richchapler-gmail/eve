namespace maas.Service;

// What the tray's hover shows: the build running, the one on main, and how each job last went; written by the jobs, read by the tray.
public static class ServiceState
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JobResult> Results = new(StringComparer.Ordinal);

    public static string Installed { get; private set; } = "unknown";
    public static string Available { get; private set; } = "not looked yet";

    // Raised when Update has looked at main, and when a pass ends; the tray answers a Check for Updates from them.
    public static event Action? BuildsSet;
    public static event Action? PassFinished;

    public const string NothingNewer = "nothing newer";
    public const string Installing = ", installing";

    public static void SetBuilds(string installed, string available)
    {
        lock (Gate)
        {
            Installed = installed;
            Available = available;
        }
        BuildsSet?.Invoke();
    }

    public static void Record(IEnumerable<JobResult> results)
    {
        lock (Gate)
        {
            foreach (var result in results)
                Results[result.Name] = result;
        }
        PassFinished?.Invoke();
    }

    // The answer a Check for Updates gives in its notification, in plain words.
    public static string CheckAnswer(string installed, string available, IEnumerable<JobResult> jobs)
    {
        string failed = string.Join(", ", jobs.Where(job => !job.Succeeded).Select(job => job.Name));
        string answer = available == NothingNewer ? $"eve is up to date, build {installed}"
            : available.EndsWith(Installing, StringComparison.Ordinal) ? $"Updating to {available[..^Installing.Length]}; eve restarts by itself when it is ready"
            : $"Could not check for updates: {available}";
        return failed.Length > 0 ? $"{answer}. Failed: {failed}" : answer;
    }

    public static IReadOnlyList<JobResult> Jobs()
    {
        lock (Gate)
            return Results.Values.OrderBy(result => result.Name, StringComparer.Ordinal).ToArray();
    }
}
