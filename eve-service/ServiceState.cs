namespace maas.Service;

// What the tray's hover shows: the build running, the one on main, and how each job last went; written by the jobs, read by the tray.
public static class ServiceState
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JobResult> Results = new(StringComparer.Ordinal);

    public static string Installed { get; private set; } = "unknown";
    // When the build running was put in place, which the panel shows as Last Updated.
    public static DateTimeOffset? InstalledAt { get; private set; }

    public static string Available { get; private set; } = "not looked yet";

    // The questions waiting on the owner as last read; none until the panel first asks.
    public static IReadOnlyList<maas.Data.Approval> Approvals { get; private set; } = [];

    public static void SetApprovals(IReadOnlyList<maas.Data.Approval> approvals)
    {
        lock (Gate)
            Approvals = approvals;
    }

    // When the service last looked at main, so the panel's Check for Updates knows its look is done.
    public static DateTimeOffset? Checked { get; private set; }

    public const string NothingNewer = "nothing newer";
    public const string Installing = ", installing";
    // A newer main whose build and test or deploy has not passed is named but not taken.
    public const string WaitingForChecks = ", waiting on checks";
    public const string FailedChecks = ", checks failed";

    // The last whole home backup, which Hearth's status answer says.
    public static string Backup { get; private set; } = "none";

    public static void SetBackup(string standing)
    {
        lock (Gate)
            Backup = standing;
    }

    public static void SetInstalledAt(DateTimeOffset at)
    {
        lock (Gate)
            InstalledAt = at;
    }

    public static void SetBuilds(string installed, string available)
    {
        lock (Gate)
        {
            Installed = installed;
            Available = available;
            Checked = DateTimeOffset.Now;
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

    // The hover's words by the status standard: the build and Current or the newer build waiting, nothing more, since a failure's reason ran
    // off the 127 characters Windows shows; Copy Error, the service's error log and eve's Logs hold it whole.
    public static string Status(string installed, string available)
    {
        string newer = available == NothingNewer ? "Current"
            : available.StartsWith("Build ", StringComparison.Ordinal) ? "Update: " + available["Build ".Length..]
            : available;
        string text = $"eve {installed} | {newer}";
        return text.Length <= 127 ? text : text[..127];
    }

    public static IReadOnlyList<JobResult> Jobs()
    {
        lock (Gate)
            return Results.Values.OrderBy(result => result.Name, StringComparer.Ordinal).ToArray();
    }
}
