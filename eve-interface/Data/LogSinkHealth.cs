using System;

namespace maas.Data;

// The one sentence every channel says about its own log sink, so the desktop footer and the functions agree.
// Silence is not the measure, since Logs takes only failures and narrated types; a queued line not confirmed written is: eve-documentation/DECISIONS.md#decision-what-a-log-row-must-and-must-not-say.
public enum LogSinkState
{
    // No sink attached. Narration stays on screen and reaches no table.
    NotConfigured,

    // Nothing has needed writing yet. Ordinary, and not a complaint.
    Quiet,

    // The last batch was confirmed written and nothing is waiting.
    Written,

    // Lines were accepted and have not been confirmed for longer than a turn should take.
    Unconfirmed,

    // A send threw. The lines are still held and the next line logged tries again.
    Failed
}

public sealed record LogSinkHealth(LogSinkState State, string Line)
{
    // A turn's narration is written when the turn ends, so a batch outstanding for longer than this
    // is outstanding because something is wrong rather than because a turn is still running.
    public static readonly TimeSpan LongerThanATurn = TimeSpan.FromMinutes(2);

    public bool IsHealthy => State is not (LogSinkState.Unconfirmed or LogSinkState.Failed);

    public static LogSinkHealth Of(
        bool hasSink,
        DateTimeOffset? lastConfirmedWrite,
        DateTimeOffset? oldestUnconfirmed,
        Exception? lastFailure,
        DateTimeOffset now)
    {
        if (!hasSink)
            return new LogSinkHealth(
                LogSinkState.NotConfigured,
                "no log sink: narration stays on this screen and reaches no table");

        // Asked before the clock, because a send that threw is the stronger fact: it names a cause.
        if (lastFailure is not null)
            return new LogSinkHealth(
                LogSinkState.Failed,
                $"lines were accepted and could not be sent - {lastFailure.GetType().Name}: " +
                $"{lastFailure.Message.Split('\n')[0].Trim()}");

        if (oldestUnconfirmed is { } waiting && now - waiting > LongerThanATurn)
            return new LogSinkHealth(
                LogSinkState.Unconfirmed,
                $"lines queued at {DisplayClock.Clock(waiting)} have not been written, " +
                $"{Span(now - waiting)} ago");

        if (lastConfirmedWrite is { } written)
            return new LogSinkHealth(
                LogSinkState.Written,
                $"last row written {DisplayClock.Clock(written)}");

        // The ordinary state, said in full so nobody reads it as a broken sink and goes looking.
        return new LogSinkHealth(
            LogSinkState.Quiet,
            "nothing has needed writing: Logs takes failures and the narrated types, " +
            "so a quiet log is a working one");
    }

    // How often held lines are sent again while the bar says they are held, so the line clears once the sink takes them.
    public static readonly TimeSpan HeldLogsRetryEvery = TimeSpan.FromSeconds(20);

    public const string WaitingForDataExplorerLine = "Logs pending Data Explorer";

    // A stopped cluster is waited for rather than reported as broken, the same reading every page gives it.
    public static string FooterLine(string destination, Exception? failure, LogSinkHealth health)
        => maas.Diagnostics.DataExplorerStoppedFailure.Matches(failure)
            ? WaitingForDataExplorerLine
            : $"Logs are not reaching {destination}: {health.Line}";

    private static string Span(TimeSpan elapsed)
        => elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m"
            : $"{(int)elapsed.TotalMinutes}m";
}
