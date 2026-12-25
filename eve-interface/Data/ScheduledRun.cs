using System;

namespace maas.Data;

// A scheduled run's report, told apart from the person's words by how its prompt opens: developers may log, never write memory, so send_event
// turns one into a Logs row and enrich_prompt keeps nothing of one. decision-a-scheduled-run-logs-and-never-writes-memory
public static class ScheduledRun
{
    public const string Prefix = "(scheduled task";

    // Matched at the start alone, since one of the person's own messages quotes the prefix mid-sentence.
    public static bool Is(string? prompt)
        => prompt is not null && prompt.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    // The job that ran, "Hourly 15" from "(scheduled task: Hourly 15) run of ...", or empty when the prompt names none.
    public static string JobName(string? prompt)
    {
        if (!Is(prompt))
            return string.Empty;
        string rest = prompt!.TrimStart()[Prefix.Length..];
        int close = rest.IndexOf(')');
        string named = close < 0 ? string.Empty : rest[..close];
        return named.TrimStart(':', ' ').Trim();
    }

    // The run's one Logs row: the job as Activity and the report as Message, on the records hub as every Logs write is. One of eve's own signed in as
    // itself is the Activity, and the job it named the Reason, or it could file a report as somebody else.
    public static LogCapture LogRow(string? prompt, string? response, string? channel, DateTimeOffset now, string? agent = null)
        => new(Guid.NewGuid().ToString("N"), now, LogTypes.Scheduled, agent ?? JobName(prompt), string.Empty, LogLevels.Info, string.Empty, string.Empty,
            (response ?? string.Empty).Trim(), agent is null || agent == JobName(prompt) ? string.Empty : $"The report names itself {JobName(prompt)}", 0, channel ?? string.Empty, string.Empty, maas.Diagnostics.AppLog.CurrentSource);
}
