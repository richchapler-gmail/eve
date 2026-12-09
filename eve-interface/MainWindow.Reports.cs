using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// Results reports on Trials: a finished run's report and its evaluation's are written to Reports once, and Copy report and Save report hand either
// out whole.
public sealed partial class MainWindow
{
    // Runs this window has written a report for, or is writing one for, so the redraw every ten seconds writes each once.
    private readonly HashSet<string> _reportsRecorded = new(StringComparer.Ordinal);

    // Set when Reports cannot be read, so a database deployed before the table existed is said once rather than every ten seconds.
    private bool _reportsUnreadableSaid;

    private static ReportRunSource ReportSourceOf(AuthorRun run)
        => new(run.Run, run.Questions, run.Spent, run.Record, run.Steps ?? new Dictionary<string, maas.Data.TrialStepRow[]>(StringComparer.Ordinal));

    private ResultsReport RunReportOf(EvaluationCard card, AuthorRun run)
        => BuildReport.ForRun(card.Evaluation, ReportSourceOf(run), BuildReport.NewReportId(), DateTimeOffset.UtcNow, SignedInAuthor(), EvaluationsEveBuild());

    // The evaluation's finished runs taken together; null until one has finished.
    private ResultsReport? EvaluationReportOf(EvaluationCard card)
    {
        if (!_authorRuns.TryGetValue(card.Evaluation.Id, out var read))
            return null;
        var finished = read.Runs.Where(run => TrialStatuses.IsFinished(run.Run.Status)).Select(ReportSourceOf).ToArray();
        return finished.Length == 0
            ? null
            : BuildReport.ForEvaluation(card.Evaluation, finished, BuildReport.NewReportId(), DateTimeOffset.UtcNow, SignedInAuthor(), EvaluationsEveBuild());
    }

    // Copy and Save as the evaluation's own Copy and Save icons, side by side; report is built at the press, so it holds what the page shows then.
    private StackPanel AuthorReportButtons(Func<ResultsReport?> report, string what)
    {
        var copy = AuthorWordButton("\uE8C8", "Copy", $"Copy {what} as Markdown, every question and answer in full");
        copy.Click += (sender, _) =>
        {
            if (report() is { } built)
                CopyTextToClipboard(ReportMarkdown.Write(built), what, sender);
            else
                ConfirmCopy(sender, "Nothing finished yet");
        };
        var save = AuthorWordButton("\uE74E", "Save", $"Save {what} as Markdown, starting in Downloads, with the JSON in the report's one form beside it under the same name");
        save.Click += async (_, _) =>
        {
            if (report() is { } built)
                await SaveReportAsync(built, what);
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copy, save } };
    }

    // Save As, so the name and the type are shown before anything is written, starting in Downloads; the JSON goes beside the Markdown under the
    // same name.
    private async Task SaveReportAsync(ResultsReport report, string what)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
                SuggestedFileName = BuildReport.FileName(report)
            };
            picker.FileTypeChoices.Add("Markdown report, with its JSON beside it", new List<string> { ".md" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var chosen = await picker.PickSaveFileAsync();
            if (chosen is null)
                return;

            string folder = Path.GetDirectoryName(chosen.Path) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(chosen.Path);
            await File.WriteAllTextAsync(chosen.Path, ReportMarkdown.Write(report), new UTF8Encoding(false)).ConfigureAwait(true);
            await File.WriteAllTextAsync(Path.Combine(folder, name + ".json"), ReportJson.Write(report), new UTF8Encoding(false)).ConfigureAwait(true);
            _log.Info($"Saved {what} as {name}.md and {name}.json in {folder}");
            SetFooterPageLine(AppTab.Evaluations, $"Saved {what} as {name}.md and {name}.json in {folder}.");
        }
        catch (Exception exception)
        {
            _log.Error($"Saving {what} failed: {exception}");
            SetFooterPageLine(AppTab.Evaluations, $"{what} could not be saved: {exception.Message}");
        }
    }

    // Each run whose Runs row says it finished and that has no report in this form yet gets one, and the evaluation's report is written beside it.
    private async Task RecordFinishedReportsAsync(EvaluationCard card)
    {
        if (_graphStore is null || !_authorRuns.TryGetValue(card.Evaluation.Id, out var read))
            return;

        var finished = read.Runs
            .Where(run => run.Record is { } record && TrialStatuses.IsFinished(record.Status) && TrialStatuses.IsFinished(run.Run.Status))
            .Where(run => !_reportsRecorded.Contains(run.Run.RunId))
            .ToArray();
        if (finished.Length == 0)
            return;

        IReadOnlyList<ReportRow> stored;
        try
        {
            stored = ReportsTable.ReadReports(KustoTable.Read(await _graphStore.QueryAsync(ReportsTable.ForEvaluationQuery(card.Evaluation.Id), CancellationToken.None).ConfigureAwait(true)));
        }
        catch (Exception exception)
        {
            if (!_reportsUnreadableSaid)
                _log.Warn($"Reports could not be read, so no report is recorded until Deploy All has created the table: {DescribeReadFailure("Reports", exception, log: false)}");
            _reportsUnreadableSaid = true;
            return;
        }

        int recorded = 0;
        foreach (var run in finished)
        {
            _reportsRecorded.Add(run.Run.RunId);
            if (ReportsTable.Holds(stored, run.Run.RunId))
                continue;

            try
            {
                var report = RunReportOf(card, run);
                await RecordReportAsync(ReportsTable.Records(report));
                recorded++;
                _log.Info($"Recorded {report.ReportId} for {run.Run.RunId} of {card.Evaluation.Id} in Reports.");
            }
            catch (Exception exception)
            {
                // Taken off the list so the next read tries again, rather than leaving a finished run without its record.
                _reportsRecorded.Remove(run.Run.RunId);
                _log.Warn($"The report for {run.Run.RunId} could not be recorded: {DescribeReadFailure("Reports", exception, log: false)}");
            }
        }

        // One evaluation report for however many run reports were just written, so it always takes in the newest run.
        if (recorded == 0 || EvaluationReportOf(card) is not { } evaluationReport)
            return;
        try
        {
            await RecordReportAsync(ReportsTable.Records(evaluationReport));
            _log.Info($"Recorded {evaluationReport.ReportId}, the report of {card.Evaluation.Id} over its finished runs, in Reports.");
        }
        catch (Exception exception)
        {
            _log.Warn($"The report of {card.Evaluation.Id} could not be recorded: {DescribeReadFailure("Reports", exception, log: false)}");
        }
    }

    // A report's parts go through the Event Hub, since nothing reads a report back the moment it is written; Reports holds them seconds later.
    private Task RecordReportAsync(IReadOnlyList<ReportCapture> parts)
        => _sendEvent is { } writer
            ? writer.SendAsync(SendEvent.ReportKind, parts, CancellationToken.None)
            : throw new InvalidOperationException("There is no Event Hub to send the report to yet.");
}
