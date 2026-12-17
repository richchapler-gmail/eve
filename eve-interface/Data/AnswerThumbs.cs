using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// A thumb up or down on one evaluation answer, a trial's answer to one question, so the answers judged bad can be read together for what they
// share. The latest thumb on an answer is the one in force; none clears it. eve-documentation/DECISIONS.md#decision-an-answer-gets-a-thumb-and-nothing-more
public static class AnswerThumbs
{
    public const string SetFunctionName = "set_thumb";
    public const string ListFunctionName = "list_thumbs";

    // Enough runs to read what the thumbed answers share; the newest thumbs' runs come first.
    public const int MostRunsListed = 20;

    public const string Up = "up";
    public const string Down = "down";
    public const string None = "none";

    public static bool IsThumb(string? thumb) => thumb is Up or Down or None;

    // One row, sent straight to the cluster rather than through Event Hub, since the Run tab reads it back the moment it is pressed.
    public static string AppendCommand(string trialId, string questionId, string thumb, string thumbedBy, DateTimeOffset at)
        => string.Join("\n",
            $".set-or-append {EveTables.Thumbs} <|",
            "datatable(ThumbedAt: datetime, TrialId: string, QuestionId: string, Thumb: string, ThumbedBy: string)",
            "[",
            "    " + string.Join(", ",
                $"datetime({at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)})",
                KustoText.Quote(trialId), KustoText.Quote(questionId), KustoText.Quote(thumb), KustoText.Quote(thumbedBy)),
            "]",
            "| project ThumbedAt, TrialId, QuestionId, Thumb, ThumbedBy");

    // The thumb in force on each answer of these trials, the latest, and none where the latest cleared it.
    public static string LatestQuery(IEnumerable<string> trialIds)
        => $"{EveTables.Thumbs} | where TrialId in ({string.Join(", ", trialIds.Select(KustoText.Quote))})"
           + " | summarize arg_max(ThumbedAt, Thumb) by TrialId, QuestionId"
           + $" | where Thumb in ({KustoText.Quote(Up)}, {KustoText.Quote(Down)}) | project TrialId, QuestionId, Thumb";

    // Each run holding an answer whose thumb in force is this one, newest thumb first, so list_thumbs reads only those runs.
    public static string RunsWithQuery(string thumb)
        => $"{EveTables.Thumbs} | summarize arg_max(ThumbedAt, Thumb) by TrialId, QuestionId | where Thumb == {KustoText.Quote(thumb)}"
           + $" | join kind=inner ({EveTables.Trials} | extend RowRunId = tostring(Detail.runId) | where isnotempty(RowRunId) | summarize RunId = take_any(RowRunId) by TrialId) on TrialId"
           + $" | summarize Latest = max(ThumbedAt) by RunId | top {MostRunsListed} by Latest desc | project RunId";

    public static IReadOnlyDictionary<(string TrialId, string QuestionId), string> Read(IReadOnlyList<KustoRow> rows)
        => rows
            .Where(row => !string.IsNullOrEmpty(row.Text("TrialId")) && !string.IsNullOrEmpty(row.Text("QuestionId")))
            .GroupBy(row => (row.Text("TrialId")!, row.Text("QuestionId")!))
            .ToDictionary(group => group.Key, group => group.Last().Text("Thumb") ?? None);
}
