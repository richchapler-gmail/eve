using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static maas.Data.KustoText;

namespace maas.Data;

// One stored report as the Reports table lists it, without its JSON.
public sealed record ReportRow(string ReportId, string Level, string EvaluationId, string RunId, int FormVersion, DateTimeOffset WrittenAt, string WrittenBy, string EveBuild, int Parts);

// The Reports table: each report's JSON in parts of at most PartLength characters, one row per part, never updated, so a report never meets
// Data Explorer's 1 MB value limit. eve-documentation/DECISIONS.md#decision-a-results-report-is-one-form-kept-in-data-explorer
public static class ReportsTable
{
    // Sent through the Event Hub, whose event is at most 1 MB: a part of 150,000 characters stays under it even with every character escaped.
    public const int PartLength = 150_000;

    public static IReadOnlyList<string> Parts(string json)
    {
        string text = json ?? string.Empty;
        if (text.Length == 0)
            return [string.Empty];
        var parts = new List<string>();
        for (int start = 0; start < text.Length; start += PartLength)
            parts.Add(text.Substring(start, Math.Min(PartLength, text.Length - start)));
        return parts;
    }

    // One record per part, each one row of Reports, so no single event carries the whole report.
    public static IReadOnlyList<ReportCapture> Records(ResultsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string runId = report.Level == BuildReport.RunLevel && report.Runs.Count == 1 ? report.Runs[0].RunId : string.Empty;
        return Records(report.ReportId, report.Level, report.Evaluation.Id, runId, report.FormVersion, report.WrittenAt, report.WrittenBy, report.EveBuild, ReportJson.Write(report));
    }

    // Any record kept beside the reports, a run's challenge among them, told apart by its Level.
    public static IReadOnlyList<ReportCapture> Records(string reportId, string level, string evaluationId, string runId, int formVersion, DateTimeOffset writtenAt, string writtenBy, string eveBuild, string json)
    {
        var parts = Parts(json);
        return parts.Select((part, index) => new ReportCapture(reportId, level, evaluationId, runId, formVersion, writtenAt, writtenBy, eveBuild, index + 1, parts.Count, part)).ToArray();
    }

    // Every report of one evaluation, one row each, newest first, with how many parts it was written in.
    public static string ForEvaluationQuery(string evaluationId)
        => $"{EveTables.Reports} | where EvaluationId == {KustoText.Quote(evaluationId)} | summarize Written = count(), take_any(Level, EvaluationId, RunId, FormVersion, WrittenAt, WrittenBy, EveBuild, Parts) by ReportId | order by WrittenAt desc | project ReportId, Level, EvaluationId, RunId, FormVersion, WrittenAt, WrittenBy, EveBuild, Parts = iff(toint(Written) == Parts, Parts, -toint(Written))";

    public static string PartsQuery(string reportId)
        => $"{EveTables.Reports} | where ReportId == {KustoText.Quote(reportId)} | order by Part asc | project Part, Parts, ReportJsonPart";

    // A report with a part missing reads as Parts below zero, so it is never taken for a whole one.
    public static IReadOnlyList<ReportRow> ReadReports(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new ReportRow(
            row.Text("ReportId") ?? string.Empty,
            row.Text("Level") ?? string.Empty,
            row.Text("EvaluationId") ?? string.Empty,
            row.Text("RunId") ?? string.Empty,
            row.Int("FormVersion"),
            row.Time("WrittenAt") ?? default,
            row.Text("WrittenBy") ?? string.Empty,
            row.Text("EveBuild") ?? string.Empty,
            row.Int("Parts"))).ToArray();

    // The report's JSON put back together, or null when a part is missing.
    public static string? Join(IReadOnlyList<KustoRow> rows)
    {
        var parts = rows.Select(row => (Part: row.Int("Part"), Parts: row.Int("Parts"), Text: row.Text("ReportJsonPart") ?? string.Empty)).OrderBy(part => part.Part).ToArray();
        if (parts.Length == 0 || parts.Any(part => part.Parts != parts.Length) || !parts.Select(part => part.Part).SequenceEqual(Enumerable.Range(1, parts.Length)))
            return null;
        return string.Concat(parts.Select(part => part.Text));
    }

    // True when the run already has a whole report in this form, so finishing it is recorded once.
    public static bool Holds(IEnumerable<ReportRow> reports, string runId, int formVersion = BuildReport.FormVersion)
        => (reports ?? []).Any(report => report.Level == BuildReport.RunLevel && report.RunId == runId && report.FormVersion == formVersion && report.Parts > 0);
}
