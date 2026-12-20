namespace maas.Service;

// What the tray's hover shows: the build running, the one on main, and how each job last went; written by the jobs, read by the tray.
public static class ServiceState
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JobResult> Results = new(StringComparer.Ordinal);

    public static string Installed { get; private set; } = "unknown";
    public static string Available { get; private set; } = "not looked yet";

    public const string NothingNewer = "nothing newer";
    public const string Installing = ", installing";

    public static void SetBuilds(string installed, string available)
    {
        lock (Gate)
        {
            Installed = installed;
            Available = available;
        }
    }

    public static void Record(IEnumerable<JobResult> results)
    {
        lock (Gate)
        {
            foreach (var result in results)
                Results[result.Name] = result;
        }
    }

    // The hover's words by the status standard: the build, Current or the newer build waiting, and each failed job with why, cut to the 127
    // characters Windows shows, since a hover that said only "failed" left the reason nowhere the owner could read it.
    public static string Status(string installed, string available, IEnumerable<JobResult> jobs)
    {
        string newer = available == NothingNewer ? "Current"
            : available.StartsWith("Build ", StringComparison.Ordinal) ? "Update: " + available["Build ".Length..]
            : available;
        var parts = new List<string> { $"eve {installed}", newer };
        parts.AddRange(jobs.Where(job => !job.Succeeded).Select(job => $"{job.Name} failed: {job.Detail}"));
        string text = string.Join(" | ", parts);
        return text.Length <= 127 ? text : text[..127];
    }

    public static IReadOnlyList<JobResult> Jobs()
    {
        lock (Gate)
            return Results.Values.OrderBy(result => result.Name, StringComparer.Ordinal).ToArray();
    }
}
