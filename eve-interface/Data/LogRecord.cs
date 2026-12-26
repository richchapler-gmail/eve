using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One row in Logs: the record of one thing this system did, whatever did it.
// See decision-logs-is-one-table-typed-by-a-row-value.


// Rows keep the word they were written with and readers map old spellings on read, so the once-per-row ledger still matches.
// Rewriting stored rows would edit history, and a filter on the new word alone would re-extract every old transcript.
public static class LogVocabulary
{
    // Stored value -> the value readers speak today. Only entries that actually differ.
    private static readonly Dictionary<string, string> Superseded = new(StringComparer.OrdinalIgnoreCase)
    {
        [LogTypes.ExtractSuperseded] = LogTypes.Extract,
        [LogTypes.WindowsSuperseded] = LogTypes.Windows,
        [LogTypes.ProcessSuperseded] = LogTypes.Process,
        [LogTypes.LearnSuperseded] = LogTypes.Learn,
        [LogActivities.ExtractSuperseded] = LogActivities.Extract
    };

    // What a stored value means now. Anything with no entry is already current and is returned
    // unchanged, so adding a member costs nothing here.
    public static string Current(string? stored)
        => string.IsNullOrEmpty(stored) ? stored ?? string.Empty
            : Superseded.TryGetValue(stored, out string? now) ? now : stored;

    // Every stored value that reads as `current`, newest spelling first.
    // A query filters on all of them, so the predicate is built from this rather than written at each call site.
    public static IReadOnlyList<string> StoredValuesFor(string current)
    {
        var values = new List<string> { current };

        foreach (var entry in Superseded)
        {
            if (string.Equals(entry.Value, current, StringComparison.OrdinalIgnoreCase))
                values.Add(entry.Key);
        }

        return values;
    }
}

// Severity, its own column because an `app` row has no Outcome.
// WARN and ERROR are written on severity alone; INFO only for narrated types and remembered rows, so routine chatter stays out of Logs.
public static class LogLevels
{
    // Written only for the narrated types and remembered rows; NoInfoRowsTests guards it.
    public const string Info = "INFO";

    // Something needs the owner, but nothing failed: model output thrown away, a setting that will not
    // hold.
    public const string Warn = "WARN";

    public const string Error = "ERROR";

    // The two levels anything may write on severity alone. Ordered worst-first because that is the
    // order the tab's filter reads them out in.
    public static readonly string[] Written = [Error, Warn];

    // INFO remains selectable for deployment narration and the historical remembered rows.
    public const string FilterAll = "all";

    public static readonly IReadOnlyList<string> FilterValues = [FilterAll, Error, Warn, Info];

    // The Types whose INFO is kept for who said it rather than how bad it was: something the owner does, not something on a timer. A list so adding to it
    // is a visible decision; Start is one row per launch, Prepare one per conversation, Trial two per trial, its start and its end, Update the lines of an
    // Update the owner pressed, Test a run's start and outcome, Enrich one row per call with its time, as Transcribe has one per turn, Service the
    // service's start and each update it finished, Scheduled one report per scheduled run, Run each step a run says it takes, and Function one per call answered, so a failure can be read as a share.
    public static readonly string[] NarratedTypes = [LogTypes.Deploy, LogTypes.Start, LogTypes.Prepare, LogTypes.Transcribe, LogTypes.Enrich, LogTypes.Trial, LogTypes.Update, LogTypes.Test, LogTypes.Import, LogTypes.Service, LogTypes.Scheduled, LogTypes.Run, LogTypes.Function];

    // Asked at every seam that could put a row in Logs. An unknown level is written, because an unknown
    // severity is a question for the owner rather than something to drop.
    public static bool IsWritten(string? level)
        => !string.Equals(level?.Trim(), Info, StringComparison.OrdinalIgnoreCase);

    // The same question where the Type is known, because severity alone cannot tell narration from routine
    // INFO; a seam without the Type falls back to severity and drops the row.
    public static bool IsWritten(string? level, string? type)
        => IsWritten(level) || IsNarrated(type);

    public static bool IsNarrated(string? type)
        => NarratedTypes.Any(narrated => string.Equals(type?.Trim(), narrated, StringComparison.OrdinalIgnoreCase));
}

// The marker that keeps remembered INFO rows visible without surfacing routine rows that share their Level, Type, Activity and Outcome.
public static class LogMarkers
{
    // Identifies remembered rows from the retired Sleep extraction path; retained for history reads.
    public const string Remembered = "|remembered|";
}

// What one pass of a pipeline concluded. NothingToDo is not written, and stays declared so old rows still render.
// See decision-what-a-log-row-must-and-must-not-say.
public static class PipelineOutcomes
{
    public const string Ran = "Ran";
    public const string NothingToDo = "NothingToDo";
    public const string Failed = "Failed";
}

// Activities identify the current Ant Trails work in shared Logs rows.
public static class LogActivities
{
    public const string Extract = "extract";

    // The old name, kept because rows in Logs still carry it and answer whether a transcript has been attempted.
    public const string ExtractSuperseded = "extraction";

    public const string Nodes = "nodes";
    public const string Edges = "edges";
}

// One row of Logs. Spine fields are required and may be empty, which says this kind of row never carried the field; null would say unknown.
// Detail is object-valued so Type-specific numbers stay numbers and remain summable.
public sealed record LogRecord(
    string LogId,
    DateTimeOffset Timestamp,
    string Type,
    string Activity,
    string Outcome,
    string Level,
    string ConversationId,
    string ExchangeId,
    IReadOnlyList<string> SourceTranscriptIds,
    string Message,
    string Reason,
    long DurationMs,
    IReadOnlyDictionary<string, object?> Detail,
    // Channel is the caller's channel and TranscriptId names the transcript; both default to empty because not every row belongs to a turn.
    // A row no turn owns says `system` explicitly, since the empty default could not be told apart from a writer that never filled it in.
    string Channel = "",
    string TranscriptId = "",
    // What wrote the row, as AppLog.CurrentSource names it.
    string Source = "")
{
    private static readonly IReadOnlyDictionary<string, object?> NoDetail =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    private static readonly IReadOnlyList<string> NoTranscripts = Array.Empty<string>();

    // Narration, as a log row. Anything a narration row does not have is written empty rather than guessed at.
    // Type is the component's rather than a constant, so a reader can separate desktop narration from deploy narration.
    public static LogRecord ForNarration(
        string logId,
        DateTimeOffset timestamp,
        string level,
        string message,
        string conversationId,
        string type = LogTypes.Windows,
        string channel = "",
        string turnId = "",
        string source = "")
        => new(
            LogId: logId,
            Timestamp: timestamp,
            Type: string.IsNullOrWhiteSpace(type) ? LogTypes.Windows : type,
            Activity: string.Empty,
            Outcome: string.Empty,
            // Blank defaults to Warn, not Info. A narration row with no level got this far because a
            // caller forgot to say, and forgetting is not evidence that nobody needs to see it.
            Level: string.IsNullOrWhiteSpace(level) ? LogLevels.Warn : level,
            ConversationId: conversationId ?? string.Empty,
            ExchangeId: string.Empty,
            SourceTranscriptIds: NoTranscripts,
            Message: message ?? string.Empty,
            Reason: string.Empty,
            DurationMs: 0,
            Detail: NoDetail,
            Channel: channel ?? string.Empty,
            TranscriptId: turnId ?? string.Empty,
            Source: source ?? string.Empty);

    // The sentence a pass writes about itself. Shared by the desktop and by the KQL the pipeline
    // issues, so the two say the same thing about the same outcome.
    public static string PipelineRunLine(string activity, string actor, string outcome, int considered)
        => PipelineRunLine(activity, actor, outcome, considered.ToString(CultureInfo.InvariantCulture));

    public static string PipelineRunLine(string activity, string actor, string outcome, string considered)
        => outcome switch
        {
            // Kept so old rows still render as they were written; see PipelineOutcomes.
            PipelineOutcomes.NothingToDo =>
                $"Pipeline {activity} by {actor}: nothing owed, nothing run.",
            PipelineOutcomes.Failed =>
                $"Pipeline {activity} by {actor}: FAILED with {considered} row(s) owed.",
            _ =>
                $"Pipeline {activity} by {actor}: ran over {considered} owed row(s)."
        };
}
