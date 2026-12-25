using System.Text.Json;
using System.Text.RegularExpressions;
using maas.Data;
using maas.Deploy;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// What a try on a test copy tells Logs, kept beside the run and written there by main: whoever may send one line to the live eve's records hub may
// write any of her tables, so a branch's code holds no such right. decision-main-writes-a-trys-lines-to-logs
public static class TryLines
{
    public const string FileName = "eve-deploy-lines.jsonl";

    // Said by main and never read from the file, so Logs show which lines a try wrote whatever the lines themselves say.
    public const string Source = "github try";

    // A failed try tells some 500 lines; the rest is a file nobody honest wrote.
    public const int MostLines = 2000;
    public const int LongestMessage = 8000;

    // Longer than any try may take, waiting for its copy included.
    private static readonly TimeSpan Oldest = TimeSpan.FromHours(6);

    // The health check asks several things at once, and each tells Logs when it is done.
    private static readonly object Gate = new();

    private sealed record Kept(DateTimeOffset Timestamp, string Level, string Message);

    // Beside the run's rows, which the workflow uploads; null for a run that writes to Logs itself: the live eve's, main's own for a copy's front
    // door, and one off GitHub.
    public static string? PathFor(DeployContext context, string? runnerTemp)
        => context.WritesFrontDoor || string.IsNullOrWhiteSpace(runnerTemp) ? null : Path.Combine(runnerTemp, "deploy", FileName);

    // GitHub masks its secrets in a run's log and not in a file it keeps, which anybody may download from a public repository.
    public static void Keep(string path, IEnumerable<LogEntry> entries, DeployContext context)
    {
        string[] secret = [.. new[] { context.SubscriptionId, context.TenantId, context.PublisherEmail, Environment.GetEnvironmentVariable("AZURE_CLIENT_ID") }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!)];
        string[] lines = [.. entries.Select(entry => JsonSerializer.Serialize(new Kept(entry.Timestamp, entry.Level,
            secret.Aggregate(entry.Message, (message, value) => message.Replace(value, "***", StringComparison.OrdinalIgnoreCase)))))];
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllLines(path, lines);
        }
    }

    // A branch's words read as text: a time, a level and a message and nothing else, so a line cannot choose its type, its source or whose turn it is.
    // One that speaks for an instance that is no test copy is left out, since the live eve's own deploy is read by those words.
    public static (IReadOnlyList<LogEntry> Lines, int LeftOut) Read(IEnumerable<string> file, IReadOnlyCollection<string> copies, DateTimeOffset now)
    {
        var lines = new List<LogEntry>();
        int leftOut = 0;
        foreach (string text in file.Where(text => !string.IsNullOrWhiteSpace(text)))
        {
            if (lines.Count < MostLines && Parse(text) is { } kept && SpeaksForACopy(kept.Message, copies))
                lines.Add(new LogEntry(
                    kept.Timestamp > now - Oldest && kept.Timestamp <= now ? kept.Timestamp : now,
                    Guid.NewGuid().ToString("n"),
                    kept.Level,
                    kept.Message.Length > LongestMessage ? kept.Message[..LongestMessage] : kept.Message,
                    LogTypes.Deploy,
                    Source: Source));
            else
                leftOut++;
        }
        return (lines, leftOut);
    }

    private static Kept? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<Kept>(text) is { Message: { } message, Level: LogLevels.Info or LogLevels.Warn or LogLevels.Error } kept
                && !string.IsNullOrWhiteSpace(message) ? kept : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool SpeaksForACopy(string message, IReadOnlyCollection<string> copies)
        => Regex.Match(message, @"^\s*(?:Deploy|Try) of (?<instance>[^\s:]+)", RegexOptions.IgnoreCase) is not { Success: true } named
            || copies.Contains(named.Groups["instance"].Value, StringComparer.Ordinal);

    // Run by main's own workflow, tries to logs, once a try has ended.
    public static async Task<int> RunAsync(string path)
    {
        var credential = DeployAll.Credential(DeployAll.Required("AZURE_TENANT_ID"));
        var (context, _) = await DeployAll.ContextAsync(credential, DeployAll.Required("AZURE_TENANT_ID"), DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        var (lines, leftOut) = Read(File.ReadLines(path), [.. context.TestCopyContexts().Select(copy => copy.PermanentPrefix)], DateTimeOffset.UtcNow);
        if (leftOut > 0)
            Console.WriteLine($"::warning::{leftOut} lines of the try were left out: not a line a try writes, or one that speaks for another instance");
        return lines.Count == 0 || await DeployAll.SendToLogsAsync(credential, context, lines) ? 0 : 1;
    }
}
