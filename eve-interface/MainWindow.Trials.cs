using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Deploy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace maas;

// Queuing a run: a trial is queued in Trials and played by evepipeline_trial in Azure, so the app may close while it trials.
// Composition is in maas.Data (TrialRequests, TrialTable, TrialLines); this file is wiring.
public sealed partial class MainWindow
{
    private DispatcherQueueTimer? _trialsAutoRefreshTimer;

    private static readonly TimeSpan TrialsAutoRefreshInterval = TimeSpan.FromSeconds(10);

    // Cancel on a run cancels it at once, with no question first:. Null when nothing was sent. evaluate-run-step stops a trial whose latest
    // row is finished at its next step, so trials still playing stop where they stand.
    private async Task<IReadOnlyList<TrialRow>?> CancelTrialsAsync(IReadOnlyList<TrialRow> latestTrials, Action<string> status, Action<string> failure)
    {
        if (_graphStore is null)
        {
            failure("Data Explorer is not configured, so nothing can be cancelled.");
            return null;
        }

        var cancelled = TrialRequests.CancelRunByHand(latestTrials, SignedInAuthor(), DateTimeOffset.UtcNow, TrialRequests.NewTrialId);
        if (cancelled.Count == 0)
        {
            status("Nothing is left to cancel: every trial of the run has finished.");
            return null;
        }

        try
        {
            foreach (var trial in cancelled)
                await _graphStore.ExecuteCommandAsync(TrialTable.AppendTrialCommand(trial), CancellationToken.None).ConfigureAwait(true);

            _log.Info($"Cancelled {string.Join(", ", cancelled.Select(trial => trial.TrialId))} by hand.");
            status($"Cancelled {LogDetail.Plural(cancelled.Count, "trial")}; any still playing stop at their next step.");
            return cancelled;
        }
        catch (Exception exception)
        {
            failure("The run could not be cancelled: " + DescribeReadFailure("Evaluation", exception));
            return null;
        }
    }

    // Writes the queued row, then starts the job; a job that cannot be started leaves the trial failed with the reason, never queued forever.
    // True when the run was queued and its job started.
    private async Task<bool> QueueAndStartTrialAsync(Evaluation evaluation, TrialRow? previous, IReadOnlyCollection<MemoryParameter>? trials = null, string runOrder = RunOrders.Parallel)
    {
        if (_graphStore is null)
        {
            SetFooterPageLine(AppTab.Evaluations, "Data Explorer is not configured, so no trial can be queued.");
            return false;
        }

        // A run plays the evaluation without its contested questions, read fresh at Play.
        if (ContestedQuestionsTable.Skips(evaluation))
        {
            await ReadContestedQuestionsAsync().ConfigureAwait(true);
            var leftOut = ContestedQuestionsTable.ContestedIn(evaluation, _contestedQuestionIds);
            if (leftOut.Count > 0)
            {
                evaluation = ContestedQuestionsTable.WithoutContested(evaluation, _contestedQuestionIds);
                _log.Info($"Queue {evaluation.Id}: leaving out {LogDetail.Plural(leftOut.Count, "contested question")}: {string.Join(", ", leftOut)}.");
                if (evaluation.Benchmark!.QuestionIds.Count == 0)
                {
                    SetFooterPageLine(AppTab.Evaluations, $"Every question in {evaluation.Id} is contested, so there is nothing to play.");
                    return false;
                }
            }
        }

        _log.Info($"Queue {evaluation.Id} version {evaluation.Version} 1/5: checking the evaluation ({EvaluationWords.Category(evaluation.Category)}, {LogDetail.Plural(PlayedSteps.QuestionCount(evaluation), "question")}, model {evaluation.Model}).");
        var catalog = DeployManifest.Catalog();
        var problems = EvaluationValidation.Problems(evaluation, catalog.Families.ToArray());
        if (problems.Count > 0)
        {
            _log.Warn($"Queue {evaluation.Id} stopped at 1/5: " + string.Join(" ", problems));
            SetFooterPageLine(AppTab.Evaluations, "The evaluation cannot be run: " + string.Join(" ", problems));
            return false;
        }

        try
        {
            string model = catalog.ModelFor(evaluation.Model);
            var now = DateTimeOffset.UtcNow;
            string trialId = TrialRequests.NewTrialId();
            string groupId = TrialRequests.NewRunId();
            var queued = (previous is null
                ? TrialRequests.QueuedRun(evaluation, trialId, groupId, model, SignedInAuthor(), EvaluationsEveBuild(), SpeakerTimeZone(), now, trials: trials ?? evaluation.PlayedTrials)
                : TrialRequests.RunAgain(previous, evaluation, trialId, groupId, model, SignedInAuthor(), EvaluationsEveBuild(), SpeakerTimeZone(), now))
                with { Source = Environment.MachineName, JudgeModel = catalog.ModelFor(evaluation.JudgeModel is { Length: > 0 } judge ? judge
                    : ResponseJudge.IndependentFamily(catalog.FamilyOf(JudgeModelForTrial(catalog)) ?? ResponseJudge.DefaultFamily, evaluation.Model, catalog.Families)), RunOrder = runOrder };
            _log.Info($"Queue {evaluation.Id} 2/5: built trial {trialId} of run {groupId} on {model}, judged on {queued.JudgeModel}, memory {queued.MemoryType}; its evaluation snapshot is {queued.EvaluationSnapshotJson.Length} characters.");

            await ClearStuckTrialsAsync();
            // Every trial of the Play is queued now and given its own job, so the queue in evaluate-start-trial can play them side by side.
            var every = TrialRequests.EveryTrial(queued, TrialRequests.NewTrialId, now);
            _log.Info($"Queue {evaluation.Id} 3/5: writing {LogDetail.Plural(every.Count, "queued row")} to Trials.");
            foreach (var row in every)
                await _graphStore.ExecuteCommandAsync(TrialTable.AppendTrialCommand(row), CancellationToken.None).ConfigureAwait(true);
            // The run is written beside its trials, so it exists before any of them starts: eve-documentation/DECISIONS.md#decision-a-run-is-a-row-of-its-own-beside-its-evaluation
            // A run row that cannot be written does not stop the trials, which the page still groups into their run.
            try
            {
                await _graphStore.ExecuteCommandAsync(RunsTable.AppendCommand(RunsTable.Queued(every, now)), CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                _log.Warn($"Queue {evaluation.Id} 3/5: run {groupId} could not be written to Runs: {DescribeReadFailure("Evaluation", exception)}");
            }
            _log.Info($"Queue {evaluation.Id} 4/5: Trials holds {string.Join(", ", every.Select(row => row.TrialId))}; starting evepipeline_trial for each.");

            SetFooterPageLine(AppTab.Evaluations, $"Queued {LogDetail.Plural(every.Count, "trial")} for {evaluation.Id} version {evaluation.Version} on {model}; starting the jobs in Azure…");

            int startedCount = 0;
            foreach (var row in every)
                startedCount += await StartTrialPipelineAsync(row) ? 1 : 0;
            bool started = startedCount == every.Count;
            _log.Info($"Queue {evaluation.Id} 5/5: evepipeline_trial started for {startedCount} of {LogDetail.Plural(every.Count, "trial")}.");
            if (started)
                SetFooterPageLine(AppTab.Evaluations, $"Queued {groupId}: {evaluation.Id} version {evaluation.Version} on {model}, {LogDetail.Plural(every.Count, "trial")}. {(RunOrders.IsSerial(runOrder) ? "Serial: one trial at a time in Azure." : $"Parallel: up to {TrialQueue.MostAtOnce} trials play at once in Azure.")}");

            await RefreshEvaluationCardAsync(evaluation.Id);
            return started;
        }
        catch (Exception exception)
        {
            SetFooterPageLine(AppTab.Evaluations, "The trial could not be queued: " + DescribeReadFailure("Evaluation", exception));
            return false;
        }
    }

    // createRun as you on evepipeline_trial; Role Assignment You Data Factory grants the role it needs.
    // eve-documentation/DECISIONS.md#decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
    private async Task<bool> StartTrialPipelineAsync(TrialRow trial)
    {
        string reason;

        try
        {
            var context = BuildDeployContext();
            var credential = await GetDeploymentUserCredentialAsync(context, CancellationToken.None).ConfigureAwait(true);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(60), CancellationToken.None).ConfigureAwait(true);

            string uri = TrialRequests.CreateRunUri(
                DeployDataFactoryPipelines.FactoryId(context),
                DeployDataFactoryTrialPipeline.PipelineName(context),
                DeployDataFactoryPipelines.ApiVersion);

            using var response = await http.PostAsync(uri, new StringContent(TrialRequests.CreateRunBody(trial).ToJsonString(), Encoding.UTF8, "application/json")).ConfigureAwait(true);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(true);

            if (response.IsSuccessStatusCode)
            {
                _log.Info($"Trial {trial.TrialId} started in {context.DataFactoryName}: {DeployArm.Trim(body)}");
                return true;
            }

            reason = $"{(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}"
                + (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized
                    ? " Run the Role Assignment You Data Factory row on Deploy, which grants Data Factory Contributor on the factory."
                    : string.Empty);
        }
        catch (Exception exception)
        {
            reason = DescribeReadFailure("Evaluation", exception);
        }

        SetFooterPageLine(AppTab.Evaluations, $"Trial {trial.TrialId} was queued and its job could not be started: {reason}");

        if (_graphStore is not null)
        {
            try
            {
                var failed = TrialRequests.WithStatus(trial, TrialStatuses.Failed, "the job could not be started: " + reason, DateTimeOffset.UtcNow, ended: true);
                await _graphStore.ExecuteCommandAsync(TrialTable.AppendTrialCommand(failed), CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                _log.Error($"Trial {trial.TrialId} could not be marked failed after its job did not start: {exception.Message}");
            }
        }

        return false;
    }

    // Before a trial is queued or resumed, and when Evaluation is read: unfinished trials with no evepipeline_trial run behind them are marked failed,
    // so they cannot hold the queue or show as running forever. Anything it cannot read leaves every trial as it was. Returns how many it marked.
    private async Task<int> ClearStuckTrialsAsync()
    {
        if (_graphStore is null)
            return 0;

        try
        {
            var unfinished = TrialTable.ReadQueue(KustoTable.Read(await _graphStore.QueryAsync(TrialTable.QueueQuery(), CancellationToken.None).ConfigureAwait(true)));
            if (unfinished.Count == 0)
                return 0;

            var context = BuildDeployContext();
            var credential = await GetDeploymentUserCredentialAsync(context, CancellationToken.None).ConfigureAwait(true);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(60), CancellationToken.None).ConfigureAwait(true);
            var now = DateTimeOffset.UtcNow;
            using var response = await http.PostAsync(
                TrialRequests.ActiveRunsUri(DeployDataFactoryPipelines.FactoryId(context), DeployDataFactoryPipelines.ApiVersion),
                new StringContent(TrialRequests.ActiveRunsBody(DeployDataFactoryTrialPipeline.PipelineName(context), now).ToJsonString(), Encoding.UTF8, "application/json")).ConfigureAwait(true);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                _log.Warn($"Stuck trials were not checked: the factory answered {(int)response.StatusCode}: {DeployArm.Trim(body)}");
                return 0;
            }

            int marked = 0;
            foreach (var entry in TrialRequests.Stuck(unfinished, TrialRequests.ActiveRunCount(body)))
            {
                var latest = TrialTable.ReadTrials(KustoTable.Read(await _graphStore.QueryAsync(TrialTable.TrialHistoryQuery(entry.TrialId), CancellationToken.None).ConfigureAwait(true))).LastOrDefault();
                if (latest is null)
                    continue;
                await _graphStore.ExecuteCommandAsync(TrialTable.AppendTrialCommand(TrialRequests.WithStatus(latest, TrialStatuses.Failed, TrialRequests.StuckReason, now, ended: true)), CancellationToken.None).ConfigureAwait(true);
                _log.Info($"Trial {entry.TrialId} was {entry.Status} with no evepipeline_trial run behind it; marked failed.");
                marked++;
            }
            return marked;
        }
        catch (Exception exception)
        {
            _log.Warn("Stuck trials were not checked: " + exception.Message);
            return 0;
        }
    }

    private static string EvaluationsEveBuild()
    {
        try
        {
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (InvalidOperationException)
        {
            return "unpackaged";
        }
    }

    private static string FormatTrialTime(DateTimeOffset value) => DisplayClock.Format(value, "yyyy-MM-dd HH:mm:ss");

    // One timer for the Evaluate pages, reading every evaluation whose trials are still on their way.
    // A tick reads nothing once every trial on screen has finished.
    private void StartTrialsAutoRefresh()
    {
        _trialsAutoRefreshTimer ??= DispatcherQueue.CreateTimer();
        _trialsAutoRefreshTimer.Interval = TrialsAutoRefreshInterval;
        _trialsAutoRefreshTimer.IsRepeating = true;
        _trialsAutoRefreshTimer.Tick -= TrialsAutoRefreshTimer_Tick;
        _trialsAutoRefreshTimer.Tick += TrialsAutoRefreshTimer_Tick;
        _trialsAutoRefreshTimer.Start();
    }

    private void StopTrialsAutoRefresh() => _trialsAutoRefreshTimer?.Stop();

    private async void TrialsAutoRefreshTimer_Tick(DispatcherQueueTimer sender, object? args)
    {
        // History and Run draw nothing on their own between presses, so the tick reads their runs while one is still playing.
        if (_selectedTab is AppTab.History or AppTab.Run)
        {
            if (SelectedEvaluationCard() is not { } chosen)
                return;
            if (chosen.Summary.AnyUnfinished)
                await RefreshEvaluationCardAsync(chosen.Evaluation.Id);
            if (SelectedEvaluationCard() is { } refreshed)
                ReadAuthorRunsWhenDue(refreshed);
            return;
        }

        if (EvaluationsPagePanel.Visibility != Visibility.Visible)
            return;

        foreach (var card in _evaluations.Where(card => card.Summary.AnyUnfinished).ToArray())
            await RefreshEvaluationCardAsync(card.Evaluation.Id);
    }

    // The zone a remembered turn's time is read in, as Configure sets it.
    private string SpeakerTimeZone() => ConfigureSettings.SpeakerTimeZone;
}
