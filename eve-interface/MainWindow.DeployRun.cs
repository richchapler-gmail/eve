using maas.Providers;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.ApplicationModel.DataTransfer;
using Azure.Core;
using maas.Azure;
using maas.Deploy;
using maas.Diagnostics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace maas;

// Running Deploy and Confirm: probing each step, running the selected steps in dependency order and reporting the outcome.
public sealed partial class MainWindow
{
    private bool _isDeployRunning;
    private DateTimeOffset _deployStartedAt;
    private DispatcherQueueTimer? _deployElapsedTimer;
    private DateTimeOffset _deployStepStartedAt;
    private string _deployOperation = "Deploying";
    private long _deployActionVersion;
    private string _deployActionTargetIdentity = string.Empty;

    // Where each row of the run in progress stands, which the header counts every second.
    private readonly DeployRunTally _deployRunTally = new();

    // What each step reported this run, such as the endpoints it produced; cleared at the start of each Deploy All.
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _deployStepOutputs = new(StringComparer.OrdinalIgnoreCase);
    // The steps this run cancelled before they confirmed, whose recorded values carry forward rather than being withheld as a failure's are.
    private readonly HashSet<string> _deployCancelledStepIds = new(StringComparer.OrdinalIgnoreCase);
    private RunCancellation? _deployStepCancellation;

    // Each selected check has its own deadline; cancellation never publishes an old verdict.
    private async Task<DeployStepPresence?> ProbeStepAsync(
        DeployStepRow row,
        DeployContext context,
        CancellationToken cancellationToken)
    {
        var timeout = row.Step.ProbeTimeout;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            var presence = await row.Step.CheckAsync(context, deadline.Token);
            LogProbe(row, presence);
            return presence;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            var presence = DeployStepPresence.Unknown($"no answer from Azure within {timeout.TotalSeconds:0}s");
            LogProbe(row, presence);
            return presence;
        }
        catch (Exception ex)
        {
            var presence = DeployStepPresence.Unknown(ex.Message);
            LogProbe(row, presence);
            return presence;
        }
    }

    // Only the failure verdict is ERROR; requests, comparisons and progress retain their INFO level.
    private void LogProbe(DeployStepRow row, DeployStepPresence presence)
    {
        string verdict = presence.State switch
        {
            DeployStepPresenceState.Exists => "CONFIRMED",
            DeployStepPresenceState.Differs => "DIFFERS",
            DeployStepPresenceState.Missing => "NOT DEPLOYED",
            DeployStepPresenceState.NotProven => presence.Pending ?? "NOT PROVEN",
            DeployStepPresenceState.ConfigurationPending => "CONFIGURATION PENDING",
            _ => "UNCONFIRMED"
        };

        // The first evidence line is the call; the rest are comparisons. A probe that compared
        // nothing carries no evidence, so nothing is claimed on its behalf.
        string call = presence.Evidence.Count > 0 ? $" {presence.Evidence[0]};" : string.Empty;

        DeployProbe.Narrate(_log, $"probe {row.Step.Id}:{call} {verdict}", presence, DeployRunOutcomes.Failed(row.Step.Id));
    }

    // The one place the verified/remembered distinction is enforced: a deploy-result value is only shown alongside NOT verified.
    private void ApplyPresence(
        DeployStepRow row,
        DeployStepPresence presence,
        IReadOnlyDictionary<string, string> deployed,
        bool describesThisTimestamp)
    {
        var checkedAt = DateTimeOffset.Now;

        // Set before the verdict and for every verdict: this is the working behind the badge, and matters most on an ERROR row.
        row.SetProbeEvidence(presence.Evidence);

        DeployStepState state = DeployStepStatePolicy.FromPresence(presence.State);
        switch (state)
        {
            case DeployStepState.Confirmed:
                row.MarkExists(presence.Detail, checkedAt);
                break;

            case DeployStepState.NotProven:
                row.MarkNotProven(presence.Detail, checkedAt, presence.Pending);
                break;

            case DeployStepState.ConfigurationPending:
                row.MarkConfigurationPending(presence.Detail, checkedAt);
                break;

            case DeployStepState.Divergent:
                row.MarkDiffers(presence.Detail, checkedAt);
                break;

            case DeployStepState.Error when presence.State == DeployStepPresenceState.Denied:
                row.MarkDenied(presence.Detail, checkedAt);
                break;

            case DeployStepState.Error:
                row.MarkMissing(presence.Detail, checkedAt);
                break;

            case DeployStepState.Unconfirmed:
                string? remembered = describesThisTimestamp && row.Step.DeployResultKey is { } key
                    ? GetDeployedValue(deployed, key)
                    : null;

                row.MarkUnconfirmed(presence.Detail, remembered, checkedAt);
                break;

            default:
                throw new InvalidOperationException($"Presence {presence.State} resolved to unsupported deploy state {state}.");
        }
    }

    // Confirmation is awaited so the snapshot includes the verdict, not an in-flight check.
    private async Task ConfirmStepAsync(DeployStepRow row, DeployContext context, CancellationToken cancellationToken, bool explicitConfirmation = false)
    {
        if (explicitConfirmation)
            row.BeginConfirmation();
        else
            row.MarkChecking();
        if (_isDeployRunning)
            row.IsEnabled = false;

        try
        {
            var presence = await ProbeStepAsync(row, context, cancellationToken);
            if (presence == null || cancellationToken.IsCancellationRequested)
            {
                row.MarkFailed("Confirmation cancelled; not confirmed.");
                return;
            }

            var deployed = LoadLatestDeployResult();
            bool describesThisTimestamp = string.Equals(
                GetDeployedValue(deployed, "timestamp"), context.Timestamp, StringComparison.OrdinalIgnoreCase);
            ApplyPresence(row, presence, deployed, describesThisTimestamp);
        }
        finally
        {
            row.EndChecking();
            if (_isDeployRunning)
                row.IsEnabled = false;
        }
    }

    // Only a step its probe confirmed afterwards is remembered as deployed on this lineage.
    private static void RecordLineageWhenConfirmed(DeployStepRow row, string? lineage)
    {
        if (lineage is not null && row.State == DeployStepState.Confirmed)
            LocalSetting.Write(DeployLineage.SettingKey(row.Step.Id), DeployLineage.Record(lineage, DateTimeOffset.UtcNow));
    }

    // What running one step produced. Skipped is distinct from both others: the step chose not to
    // act, which is neither a success to report nor a failure that makes the deployment incomplete.
    private enum DeployStepRunOutcome
    {
        Succeeded,
        Skipped,

        // Skipped because Azure already held what the step would load; reported as matched, not as a skip worth reading.
        AlreadyMatched,

        // A manual step ran and the person's work is not done yet: distinct from Failed because nothing failed, and from Skipped because the step looked.
        AwaitingPerson,

        Failed
    }

    // This run's lineage, read once when it starts; null runs every step.
    private DeployLineage.Fingerprints? _deployLineage;

    // Selection and dependency checks belong to the caller; this runs exactly one authorized step.
    private async Task<DeployStepRunOutcome> RunDeployStepAsync(DeployStepRow row, DeployContext context, CancellationToken cancellationToken)
    {
        var step = row.Step;
        var log = new DeployStepLogSink(this, row);

        // Everything a deploy step narrates is the deploy's, not the desktop's, so Logs can tell deploy lines from lines about a turn.
        using var narration = AppLog.As(LogTypes.Deploy);

        // A step whose source and settings are what it last deployed and confirmed is neither run nor probed: eve-documentation/DECISIONS.md#decision-a-deploy-step-runs-only-when-its-lineage-changed
        string? publishes = null;
        try { publishes = step.Publishes(context); }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException) { }
        string? lineage = DeployLineage.For(step.Id, publishes, _deployLineage, step.WorkType.Name);
        string? recorded = LocalSetting.Read(DeployLineage.SettingKey(step.Id));
        if (DeployLineage.UnchangedSince(recorded, lineage, DateTimeOffset.UtcNow) is { } since)
        {
            string unchanged = $"unchanged since {DisplayClock.Format(since, "MMM d h:mm tt")}";
            row.MarkExists(unchanged, DateTimeOffset.Now);
            _log.Info($"Deploy step {step.Id} not run for timestamp {context.Timestamp}: {unchanged}");
            return DeployStepRunOutcome.AlreadyMatched;
        }

        // Recorded under an older way of measuring: Azure is asked, and a step it already matches is recorded the new way instead of run.
        if (lineage is not null && DeployLineage.MeasuredOtherwise(recorded)
            && await ProbeStepAsync(row, context, cancellationToken) is { State: DeployStepPresenceState.Exists } presence)
        {
            row.MarkExists($"already matches Azure: {presence.Detail}", DateTimeOffset.Now);
            LocalSetting.Write(DeployLineage.SettingKey(step.Id), DeployLineage.Record(lineage, DateTimeOffset.UtcNow));
            _log.Info($"Deploy step {step.Id} not run for timestamp {context.Timestamp}: recorded under an older measure, and Azure already matches");
            return DeployStepRunOutcome.AlreadyMatched;
        }
        LocalSetting.Write(DeployLineage.SettingKey(step.Id), string.Empty);

        // Timed always and recorded whatever the outcome; the clock starts before sign-in because sign-in is part of what the step costs.
        var elapsed = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            row.MarkRunning($"Signing in to tenant {context.TenantId}...");
            _ = await GetDeploymentUserCredentialAsync(context, cancellationToken);
            LoadDeployAuthFields();
            row.MarkRunning($"Running against {context.Timestamp}...");

            var result = await step.RunAsync(context, log, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            string took = RecordStepElapsed(step.Id, row.Title, elapsed);

            // Before the success branch, so a skipped step can never be reported as having deployed
            // anything. Its outputs are deliberately not recorded: it produced none.
            if (result.WasSkipped)
            {
                row.MarkSkipped($"{(result.AlreadyMatched ? "Already matched" : "Skipped")}: {result.Summary}");
                _log.Info($"Deploy step {step.Id} skipped for timestamp {context.Timestamp} in {took}: {result.Summary}");

                await ConfirmStepAsync(row, context, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                RecordLineageWhenConfirmed(row, lineage);
                return result.AlreadyMatched ? DeployStepRunOutcome.AlreadyMatched : DeployStepRunOutcome.Skipped;
            }

            if (result.Succeeded)
            {
                row.MarkSucceeded(result.Summary, result.Outputs);

                // Kept so the deploy result file can report the ids and endpoints each step
                // produced, rather than the app having to rediscover them.
                _deployStepOutputs[step.Id] = result.Outputs;

                // What the probe after this step reads to judge what it finds.
                DeployRunOutcomes.Record(step.Id, succeeded: true);

                _log.Info($"Deploy step {step.Id} succeeded for timestamp {context.Timestamp} in {took}: {result.Summary}");

                await ConfirmStepAsync(row, context, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                RecordLineageWhenConfirmed(row, lineage);
                return DeployStepRunOutcome.Succeeded;
            }

            // A manual step cannot fail by not finding the work done: it is routed like a skip, and the confirmation reports NOT DEPLOYED with the instruction or CONFIRMED.
            if (step.Kind == DeployStepKind.Manual)
            {
                row.MarkAwaitingPerson(result.Summary);
                _log.Info($"Deploy step {step.Id} is awaiting a person for timestamp {context.Timestamp} after {took}: {result.Summary}");

                await ConfirmStepAsync(row, context, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return DeployStepRunOutcome.AwaitingPerson;
            }

            row.MarkFailed(result.Summary);

            // The sink is the one route that puts a failed step's reason on Deploy and in Logs.
            log.Error($"Step '{row.Title}' failed: {result.Summary}");
            _log.Error($"Deploy step {step.Id} failed for timestamp {context.Timestamp} after {took}: {result.Summary}");

            // Read by the probe after this step, as above.
            DeployRunOutcomes.Record(step.Id, succeeded: false);

            // What a failed step observed is still recorded when it observed anything, because a failed result must be able to carry a fact.
            // Guarded on Count > 0: DeployResultFile treats presence as produced this run, so an empty dictionary would erase the step's previously recorded keys.
            if (result.Outputs.Count > 0)
                _deployStepOutputs[step.Id] = result.Outputs;

            return DeployStepRunOutcome.Failed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            string took = RecordStepElapsed(step.Id, row.Title, elapsed);
            row.MarkFailed("Deploy cancelled; not confirmed.");
            log.Error($"Step '{row.Title}' cancelled after {took}; not confirmed.");
            _deployCancelledStepIds.Add(step.Id);
            DeployRunOutcomes.Record(step.Id, succeeded: false);
            return DeployStepRunOutcome.Failed;
        }
        catch (Exception ex)
        {
            string took = RecordStepElapsed(step.Id, row.Title, elapsed);

            row.MarkFailed(ex.Message);
            log.Error($"Step '{row.Title}' failed: {ex.Message}");
            _log.Error($"Deploy step {step.Id} threw after {took}: {ex}");

            // A step that threw is a step that failed, so its probe reports what it finds as an error.
            DeployRunOutcomes.Record(step.Id, succeeded: false);

            return DeployStepRunOutcome.Failed;
        }
    }

    // How long each step took this run, newest last, so a Deploy All can report where its minutes
    // went. Cleared at the start of each Deploy All.
    private readonly List<(string Id, string Title, TimeSpan Elapsed)> _deployStepElapsed = [];

    // How many Deploy All rows are running now; above one, each line a step writes is prefixed with its row's title.
    private int _runningDeploySteps;

    // Added to the run's tally and returned, so the duration rides on the outcome row the caller already writes.
    // Always in seconds and always recorded, so two runs can be compared.
    private string RecordStepElapsed(string stepId, string title, System.Diagnostics.Stopwatch clock)
    {
        clock.Stop();

        lock (_deployStepElapsed)
            _deployStepElapsed.Add((stepId, title, clock.Elapsed));

        return $"{clock.Elapsed.TotalSeconds:N1}s";
    }

    // The per-step breakdown of a Deploy All, slowest first, because the question it answers is what the run is waiting on.
    private IReadOnlyList<string> DeployElapsedSummary()
    {
        lock (_deployStepElapsed)
        {
            if (_deployStepElapsed.Count == 0)
                return [];

            // A sum of step times, not wall time: rows run together, so the run took less than this.
            var lines = new List<string>
            {
                $"Step time summed across {LogDetail.Plural(_deployStepElapsed.Count, "step")}: {_deployStepElapsed.Sum(entry => entry.Elapsed.TotalSeconds):N1}s"
            };

            lines.AddRange(_deployStepElapsed
                .OrderByDescending(entry => entry.Elapsed)
                .Select(entry => $"  {entry.Elapsed.TotalSeconds,7:N1}s  {entry.Title}"));

            return lines;
        }
    }

    // What a Deploy All actually did: a run is not all-or-nothing, so the outcome says which steps failed and which were never attempted.
    // The step id travels with the title because reconnecting rebuilds every step row, so statuses are re-applied afterwards.
    private sealed record DeployStepOutcome(string StepId, string Title, string Reason, bool AlreadyMatched = false);

    private sealed record DeployRunOutcome(
        IReadOnlyList<DeployStepOutcome> Succeeded,
        IReadOnlyList<DeployStepOutcome> Failed,
        IReadOnlyList<DeployStepOutcome> Skipped,
        IReadOnlyList<DeployStepOutcome> NotAttempted,
        IReadOnlyList<DeployStepOutcome> AwaitingPerson,
        bool Started)
    {
        // NotAttempted counts against success; Skipped and AwaitingPerson do not, because neither is a gap in the machine's work and an INCOMPLETE that fires spuriously stops being read.
        public bool IsComplete => Started && Failed.Count == 0 && NotAttempted.Count == 0;

        // Validation failed before any step ran, so nothing in Azure changed.
        public static DeployRunOutcome NotStarted { get; } = new([], [], [], [], [], false);
    }

    private async Task<DeployRunOutcome> RunPortedDeployStepsAsync(
        DeployContext context,
        IReadOnlyList<DeployStepRow> selected,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependencies,
        CancellationToken cancellationToken)
    {
        var succeeded = new List<DeployStepOutcome>();
        var failed = new List<DeployStepOutcome>();
        var skipped = new List<DeployStepOutcome>();
        var notAttempted = new List<DeployStepOutcome>();
        var awaitingPerson = new List<DeployStepOutcome>();
        var selectedIds = selected.Select(row => row.Step.Id).ToHashSet(StringComparer.Ordinal);
        var succeededIds = DeployDependencySuccesses(selectedIds, context);
        var failedIds = new HashSet<string>(StringComparer.Ordinal);
        var titles = AllDeploySteps().ToDictionary(row => row.Step.Id, row => row.Title, StringComparer.Ordinal);

        lock (_deployStepElapsed)
            _deployStepElapsed.Clear();
        _deployLineage = await Task.Run(() => DeployLineage.Read());

        // Marked the moment Deploy is pressed, so the sign-in below never looks like nothing happening; the badge says Pending, so the comment stays empty.
        foreach (DeployStepRow row in selected)
            row.MarkPending(string.Empty);

        // Signed in once before any step starts, so steps that start together do not each ask the person to sign in.
        if (selected.Count > 1)
        {
            AppendDeployLine("Signing in before the first step; a sign-in window may open.", DeployLineLevel.Step);
            try
            {
                _ = await GetDeploymentUserCredentialAsync(context, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Every row would have failed on this, so each is marked with the reason rather than the run stopping unrecorded.
                string reason = $"Sign-in before Deploy All failed: {ex.Message}";
                FailSelectedDeployRows(selected, "deploy", reason);
                return new DeployRunOutcome([], selected.Select(row => new DeployStepOutcome(row.Step.Id, row.Title, reason)).ToArray(), [], [], [], Started: true);
            }
            catch (OperationCanceledException)
            {
                // Off Pending, so a run cancelled during sign-in leaves no row claiming it is about to start.
                foreach (DeployStepRow row in selected)
                {
                    row.MarkNotAttempted("Action cancelled; not attempted.");
                    _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.NotAttempted);
                }
                throw;
            }
        }

        // Rows start as soon as every row they depend on has finished, up to a few at once; the declared edges are the whole of the order.
        // eve-documentation/DECISIONS.md#decision-the-deploy-tree-is-the-execution-plan
        var pending = selected.ToList();
        var running = new Dictionary<Task<DeployStepRunOutcome>, DeployStepRow>();
        int parallelSteps = ConfigureSettings.DeployParallelSteps;
        var finishedRows = new List<DeployStepRow>();

        foreach (DeployStepRow row in pending)
            row.MarkPending(string.Empty);

        while (pending.Count > 0 || running.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested && pending.Count > 0)
            {
                AppendDeployLine($"Deploy cancelled; {string.Join(", ", pending.Select(row => row.Title))} not attempted.", DeployLineLevel.Error);
                foreach (DeployStepRow row in pending)
                {
                    // Off Pending, so a cancelled run leaves no row claiming it is about to start.
                    row.MarkNotAttempted("Action cancelled; not attempted.");
                    notAttempted.Add(new DeployStepOutcome(row.Step.Id, row.Title, row.Status));
                    _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.NotAttempted);
                    SaveDeployRowResult(row, "deploy", false);
                }
                pending.Clear();
                ShowDeployProgress();
            }

            bool released;
            do
            {
                released = false;
                var unfinishedIds = pending.Concat(running.Values).Select(row => row.Step.Id).ToHashSet(StringComparer.Ordinal);

                foreach (DeployStepRow row in pending.ToArray())
                {
                    if (running.Count >= parallelSteps)
                        break;
                    if (DeploySelection.WaitsOnUnfinished(row.Step.Id, dependencies, unfinishedIds))
                        continue;

                    pending.Remove(row);

                    string? blocker = DeploySelection.BlockingReason(row.Step.Id, dependencies, selectedIds, succeededIds, failedIds, titles, PendingDeploySteps());
                    if (blocker != null)
                    {
                        unfinishedIds.Remove(row.Step.Id);
                        released = true;
                        row.MarkNotAttempted($"Not attempted: {blocker}");
                        row.IsEnabled = false;
                        notAttempted.Add(new DeployStepOutcome(row.Step.Id, row.Title, row.Status));
                        _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.NotAttempted);
                        AppendDeployLine($"{row.Title}: {row.Status}", DeployLineLevel.Error);
                        SaveDeployRowResult(row, "deploy", false);
                        continue;
                    }

                    _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.Running);
                    running[RunDeployStepAsync(row, context, cancellationToken)] = row;
                }
            }
            while (released && pending.Count > 0);

            ShowDeployProgress();

            if (running.Count == 0)
            {
                // Only rows that wait on each other are left, which declared edges should never allow; they are reported rather than waited on forever.
                foreach (DeployStepRow row in pending)
                {
                    row.MarkNotAttempted("Not attempted: its dependencies wait on each other");
                    notAttempted.Add(new DeployStepOutcome(row.Step.Id, row.Title, row.Status));
                    _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.NotAttempted);
                    AppendDeployLine($"{row.Title}: {row.Status}", DeployLineLevel.Error);
                    SaveDeployRowResult(row, "deploy", false);
                }
                break;
            }

            _runningDeploySteps = running.Count;
            var finished = await Task.WhenAny(running.Keys);
            DeployStepRow finishedRow = running[finished];
            running.Remove(finished);
            RecordDeployStepOutcome(finishedRow, await finished);
        }

        _runningDeploySteps = 0;
        UntickConfirmedRows();

        void RecordDeployStepOutcome(DeployStepRow row, DeployStepRunOutcome outcome)
        {
            row.IsEnabled = false;
            bool dependencySucceeded = !cancellationToken.IsCancellationRequested &&
                DeployRowResults.DependencySucceeded(row.State, outcome == DeployStepRunOutcome.Succeeded);
            var result = new DeployStepOutcome(row.Step.Id, row.Title, row.Status);
            if (outcome == DeployStepRunOutcome.Succeeded && !dependencySucceeded)
            {
                failed.Add(result);
                failedIds.Add(row.Step.Id);
                DeployRunOutcomes.Record(row.Step.Id, succeeded: false);
                AppendDeployLine($"{row.Title}: deployment readback did not succeed: {row.Status}", DeployLineLevel.Error);
            }
            else
            {
                switch (outcome)
                {
                    case DeployStepRunOutcome.Succeeded: succeeded.Add(result); break;
                    case DeployStepRunOutcome.Skipped: skipped.Add(result); break;
                    case DeployStepRunOutcome.AlreadyMatched: skipped.Add(result with { AlreadyMatched = true }); break;
                    case DeployStepRunOutcome.AwaitingPerson: awaitingPerson.Add(result); break;
                    default: failed.Add(result); failedIds.Add(row.Step.Id); break;
                }
            }
            if (dependencySucceeded)
                succeededIds.Add(row.Step.Id);
            SaveDeployRowResult(row, "deploy", dependencySucceeded);

            _deployRunTally.Set(row.Step.Id, DeployRunProgress.Finished(failedIds.Contains(row.Step.Id), row.State));
            ShowDeployProgress();

            finishedRows.Add(row);
            UntickConfirmedRows();
        }

        // Done rows drop out of the selection, so what is still ticked is what is still to do. Every finished row is looked at
        // again each time, because a row can finish before its confirmation lands, as the application registration does while its new secret propagates.
        void UntickConfirmedRows()
        {
            foreach (DeployStepRow done in finishedRows)
                if (done.Selection.Selected && DeploySelection.UntickAfterRun(done.State, succeededIds.Contains(done.Step.Id)))
                    done.Selection.Selected = false;
        }

        foreach (string line in DeployElapsedSummary())
            AppendDeployLine(line, DeployLineLevel.Detail);

        return new DeployRunOutcome(succeeded, failed, skipped, notAttempted, awaitingPerson, Started: true);
    }

    private HashSet<string> DeployDependencySuccesses(IReadOnlySet<string> selectedIds, DeployContext context)
    {
        string targetIdentity = DeployRowResults.TargetIdentityFor(context);
        var succeededIds = _deployRowResults.Where(pair => DeployRowResults.SucceededFor(pair.Value, targetIdentity))
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        succeededIds.ExceptWith(selectedIds);
        return succeededIds;
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> DeployDependencies()
        => DeploySelection.Dependencies(AllDeploySteps().Select(row => new DeployDependencyRow(
            row.Step.Id, row.Title, row.Parent?.Step.Id, row.Step.AlsoRequires, row.Step.RequiredBy)));

    // Records what this run produced into the deployment state file, one file rewritten.
    // The composer needs the ids of steps that ran and failed, to tell omit from carry forward, because a step that did not run is not a step that failed.
    private void WriteDeployResultFile(DeployContext context, IReadOnlyCollection<string> failedStepIds)
    {
        var snapshot = DeployState.Load();

        var result = DeployResultFile.Compose(
            context,
            _deployStepOutputs,
            ReadFoundryModelSpecs().Select(spec => spec.Name),
            failedStepIds,
            snapshot.Discovered);

        if (DeployState.RecordRun(context.Timestamp, result, out string failure))
        {
            string path = snapshot.Path ?? DeployState.ResolveWritePath();
            _log.Info($"Recorded deployment {context.Timestamp} in {path}");
            AppendDeployLine($"Recorded deployment {context.Timestamp} in {path}", DeployLineLevel.Step);
            return;
        }

        // Not fatal to the deployment, which has already happened, but it does mean the app is
        // running on what a previous deployment recorded, so it is reported rather than swallowed.
        _log.Error($"Failed to record the deployment result: {failure}");
        AppendDeployLine($"Could not record the deployment result: {failure}", DeployLineLevel.Error);
    }

    private void SetDeployStepButtonsEnabled(bool isEnabled)
    {
        foreach (DeployStepRow step in AllDeploySteps())
            step.IsEnabled = isEnabled;
    }

    // Routes step output into the existing Deploy line list, and mirrors step headlines onto the
    // row so the box tracks a long-running step instead of sitting on its opening status.
    private sealed class DeployStepLogSink : IDeployStepLog
    {
        private readonly MainWindow _window;
        private readonly DeployStepRow _row;

        public DeployStepLogSink(MainWindow window, DeployStepRow row)
        {
            _window = window;
            _row = row;
        }

        public void Step(string message)
        {
            _window.AppendDeployLine(Named(message), DeployLineLevel.Step);
            _window.ReportStepProgress(_row, message);
        }

        public void Detail(string message) => _window.AppendDeployLine(Named(message), DeployLineLevel.Detail);

        public void Success(string message) => _window.AppendDeployLine(Named(message), DeployLineLevel.Success);

        public void Error(string message) => _window.AppendDeployLine(Named(message), DeployLineLevel.Error);

        private string Named(string message)
            => _window._runningDeploySteps > 1 && !message.Contains(_row.Title, StringComparison.Ordinal) ? $"[{_row.Title}] {message}" : message;
    }

    // A queued headline belongs only to the active run, never a later run of the same row.
    private void ReportStepProgress(DeployStepRow row, string message)
    {
        long version = _deployActionVersion;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDeployRunning && version == _deployActionVersion)
                row.MarkProgress(message);
        });
    }

    private async void AutoDeployButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isDeployRunning)
            await RunAutoDeployAsync();
    }

    private async void ConfirmDeployButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDeployRunning)
            return;
        var selected = DeploySelection.CaptureSelected(AllDeploySteps(), row => row.Selection);
        if (selected.Count == 0)
            return;

        using var narration = AppLog.As(LogTypes.Probe);
        BeginDeployAction("Confirming", selected);
        var cancellation = new RunCancellation();
        _deployStepCancellation = cancellation;
        CancellationToken cancellationToken = cancellation.Token;
        try
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>> dependencies;
            DeployContext context;
            try
            {
                dependencies = DeployDependencies();
                context = BuildDeployContext();
                context.Validate();
                _deployActionTargetIdentity = DeployRowResults.TargetIdentityFor(context);
            }
            catch (Exception ex)
            {
                FailSelectedDeployRows(selected, "confirm", ex.Message);
                return;
            }
            try
            {
                SetDeployStatus($"Signing in as the user for confirmation in tenant {context.TenantId}...");
                _ = await GetDeploymentUserCredentialAsync(context, cancellationToken);
                LoadDeployAuthFields();
            }
            catch (Exception ex)
            {
                FailSelectedDeployRows(selected, "confirm", $"User sign-in for confirmation failed: {ex.Message}");
                return;
            }

            var selectedIds = selected.Select(row => row.Step.Id).ToHashSet(StringComparer.Ordinal);
            var succeededIds = DeployDependencySuccesses(selectedIds, context);
            var failedIds = new HashSet<string>(StringComparer.Ordinal);
            var titles = AllDeploySteps().ToDictionary(row => row.Step.Id, row => row.Title, StringComparer.Ordinal);
            int checkedCount = 0;
            int confirmedCount = 0;
            int blockedCount = 0;
            foreach (DeployStepRow row in selected)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    AppendDeployLine($"Confirm cancelled; {row.Title} and remaining selected rows were not attempted.", DeployLineLevel.Error);
                    break;
                }

                string? blocker = DeploySelection.BlockingReason(row.Step.Id, dependencies, selectedIds, succeededIds, failedIds, titles, PendingDeploySteps());
                if (blocker != null)
                {
                    row.MarkNotAttempted($"Not attempted: {blocker}");
                    row.IsEnabled = false;
                    AppendDeployLine($"{row.Title}: {row.Status}", DeployLineLevel.Error);
                    SaveDeployRowResult(row, "confirm", false);
                    _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.NotAttempted);
                    ShowDeployProgress();
                    blockedCount++;
                    continue;
                }

                _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.Running);
                ShowDeployProgress();
                bool confirmationThrew = false;
                try
                {
                    await ConfirmStepAsync(row, context, cancellationToken, explicitConfirmation: true);
                }
                catch (Exception ex)
                {
                    confirmationThrew = true;
                    row.MarkFailed($"Confirmation failed: {ex.Message}");
                    row.IsEnabled = false;
                    AppendDeployLine($"{row.Title}: {row.Status}", DeployLineLevel.Error);
                }
                _deployRunTally.Set(row.Step.Id, DeployRunProgress.Finished(confirmationThrew, row.State));
                ShowDeployProgress();
                bool confirmed = !cancellationToken.IsCancellationRequested && row.State == DeployStepState.Confirmed;
                if (confirmed)
                {
                    succeededIds.Add(row.Step.Id);
                    confirmedCount++;
                }
                else
                    failedIds.Add(row.Step.Id);
                SaveDeployRowResult(row, "confirm", confirmed);
                checkedCount++;
            }
            SetDeployStatus(cancellationToken.IsCancellationRequested
                ? $"Confirm cancelled after {LogDetail.Plural(checkedCount, "selected row")}; remaining rows unchanged."
                : $"Checked {LogDetail.Plural(checkedCount, "selected row")}: {confirmedCount} confirmed, {failedIds.Count} not confirmed, {blockedCount} blocked.");
        }
        catch (Exception ex)
        {
            AppendDeployLine($"Confirm could not complete: {ex.Message}", DeployLineLevel.Error);
            SetDeployStatus($"Confirm could not complete: {ex.Message}");
            ShowDeployBanner(ex.Message, "Remaining selected rows were not changed.");
        }
        finally
        {
            FinishDeployAction(cancellation);
        }
    }

    // What each pending row is waiting for, read at the moment a dependent asks, because a row checked earlier in the same run may have just become pending.
    private Dictionary<string, string> PendingDeploySteps()
        => AllDeploySteps()
            .Where(row => row.BadgeText != null)
            .ToDictionary(row => row.Step.Id, row => row.BadgeText!, StringComparer.Ordinal);

    private void CancelDeployButton_Click(object sender, RoutedEventArgs e)
    {
        var cancellation = _deployStepCancellation;
        if (cancellation == null || cancellation.IsCancellationRequested)
            return;
        cancellation.Cancel();
        AppendDeployLine($"Cancel requested; {_deployOperation.ToLowerInvariant()} selected rows cancelled.", DeployLineLevel.Error);
    }

    private void BeginDeployAction(string operation, IReadOnlyList<DeployStepRow> selected)
    {
        _deployRunTally.Begin(selected.Select(row => row.Step.Id));
        _deployOperation = operation;
        _deployActionVersion++;
        _deployActionTargetIdentity = string.Empty;
        _isDeployRunning = true;
        _deployFooterActivity = BeginFooterActivity(operation);
        // The last run's line on the right is the last run's; a new run says its own on the left.
        SetFooterPageLine(AppTab.Deploy, string.Empty);
        ClearDeployBannerIfCauseIsGone();
        _deployStartedAt = DateTimeOffset.Now;
        _deployStepStartedAt = _deployStartedAt;
        SetDeployStepButtonsEnabled(false);
        RefreshDeploySelectionControls();
        CancelDeployButton.IsEnabled = true;
        StartDeployElapsedTimer();
    }

    private void FinishDeployAction(RunCancellation cancellation)
    {
        if (ReferenceEquals(_deployStepCancellation, cancellation))
            _deployStepCancellation = null;
        cancellation.Dispose();
        StopDeployElapsedTimer();
        _isDeployRunning = false;
        if (_deployFooterActivity is int activity)
            CompleteFooterActivity(activity);
        _deployFooterActivity = null;
        SetFooterProgress(null);
        SetDeployStepButtonsEnabled(true);
        RefreshDeploySelectionControls();
        CancelDeployButton.IsEnabled = false;
        string completionStatus = _deployStatus;
        try
        {
            if (_runtimeReconnectPending)
            {
                ReconnectRuntime();
                AppendDeployLine($"Reconnected to deployment {DeployTimestamp}; untouched values retain their previous configuration.", DeployLineLevel.Step);
            }
            SetDeployStatus(completionStatus);
        }
        catch (Exception ex)
        {
            _runtimeReconnectPending = true;
            AppendDeployLine($"Runtime reconnect failed: {ex.Message}", DeployLineLevel.Error);
            SetDeployStatus($"{completionStatus} Runtime reconnect failed: {ex.Message}");
            ShowDeployBanner(ex.Message, "Runtime reconnect failed; restart MaaS after repairing its configuration.");
        }
        finally
        {
            ShowDeployRowResultsProblem();
        }
    }

    private void FailSelectedDeployRows(IReadOnlyList<DeployStepRow> selected, string operation, string message)
    {
        AppendDeployLine(message, DeployLineLevel.Error);
        foreach (DeployStepRow row in selected)
        {
            row.MarkFailed(message);
            row.IsEnabled = false;
            SaveDeployRowResult(row, operation, false);
            _deployRunTally.Set(row.Step.Id, DeployRunRowPhase.Failed);
        }
        SetDeployStatus(message);
        ShowDeployBanner(message, "Selected rows could not complete the requested action.");
    }

    // The fingerprint of what Deploy All publishes as of the last run that deployed every row whole.
    private const string DeployedSourceSetting = "Deploy.DeployedSource";

    // A build that passed its tests deploys itself when what Deploy All publishes changed, every row, watched on Log; one that cannot start says why.
    private async Task DeployIfChangedAsync()
    {
        string? source = await Task.Run(() => DeploySource.Fingerprint());
        string? deployed = LocalSetting.Read(DeployedSourceSetting);
        if (_isDeployRunning)
            return;
        if (!DeploySource.IsDue(source, deployed))
        {
            // Said either way, so whether Azure runs this source is read from Logs, from any channel.
            _log.Info($"Deploy: nothing to deploy; Azure runs source {deployed ?? "none recorded"}, this build is {source ?? "unreadable"}.", LogTypes.Deploy);
            return;
        }

        ShowLogsOf(LogTypes.Deploy);
        LoadDeployAuthFields();
        RefreshDeploy();
        SeedRowsFromKnownValues();
        if (!DeployStart.CanStart(_deployTenantId))
        {
            _log.Warn("Deploy: what Deploy All publishes changed, but no tenant is set, so nothing was deployed; set it on Deploy.", LogTypes.Deploy);
            return;
        }
        DeploySelection.SetAll(AllDeploySteps().Select(row => row.Selection).ToArray(), true);
        RefreshDeploySelectionControls();
        _log.Info("Deploy: what Deploy All publishes changed since the last deploy, so every row deploys now.", LogTypes.Deploy);
        await RunAutoDeployAsync();
    }

    private async Task RunAutoDeployAsync()
    {
        var selected = DeploySelection.CaptureSelected(AllDeploySteps(), row => row.Selection);
        if (selected.Count == 0)
            return;
        bool everyRow = selected.Count == AllDeploySteps().Count();
        string? source = everyRow ? await Task.Run(() => DeploySource.Fingerprint()) : null;
        using var narration = AppLog.As(LogTypes.Deploy);
        string timestamp = GenerateDeployTimestamp();
        _deployTimestamp = timestamp;
        // The composer carries forward untouched outputs; this dictionary holds only this run's writes.
        _deployStepOutputs.Clear();
        _deployCancelledStepIds.Clear();
        DeployRunOutcomes.Reset();
        BeginDeployAction("Deploying", selected);
        var cancellation = new RunCancellation();
        _deployStepCancellation = cancellation;
        CancellationToken cancellationToken = cancellation.Token;
        DeployRunOutcome outcome = DeployRunOutcome.NotStarted;
        try
        {
            DeployContext context;
            IReadOnlyDictionary<string, IReadOnlyList<string>> dependencies;
            try
            {
                // Resolve the complete plan before any row can sign in or change a resource.
                dependencies = DeployDependencies();
                context = BuildDeployContext() with { Timestamp = timestamp };
                context.Validate();
                _deployActionTargetIdentity = DeployRowResults.TargetIdentityFor(context);
            }
            catch (Exception ex)
            {
                FailSelectedDeployRows(selected, "deploy", ex.Message);
                return;
            }

            outcome = await RunPortedDeployStepsAsync(context, selected, dependencies, cancellationToken);
            WriteDeployResultFile(context, DeployResultWrite.WithheldStepIds(outcome.Failed.Select(failure => failure.StepId), _deployCancelledStepIds));
            _log.Info($"Auto-deploy completed: timestamp={timestamp}");
        }
        catch (Exception ex)
        {
            AppendDeployLine($"Deploy could not complete: {ex.Message}", DeployLineLevel.Error);
            SetDeployStatus($"Deploy could not complete: {ex.Message}");
        }
        finally
        {
            try
            {
                CompleteDeploy(outcome, timestamp, cancellation.IsCancellationRequested);
                if (source is not null && outcome.IsComplete && !cancellation.IsCancellationRequested)
                {
                    LocalSetting.Write(DeployedSourceSetting, source);
                    _log.Info($"Deploy: Azure now runs source {source}.", LogTypes.Deploy);
                }
            }
            finally
            {
                FinishDeployAction(cancellation);
            }
        }
    }

    // How a run ended goes on the footer's line as its result, green, or as a failure, red, rather than as the page's line, so the footer's colour
    // says it.
    private void ReportDeployOutcome(string text, bool succeeded)
    {
        _deployStatus = text;
        SetFooterPageLine(AppTab.Deploy, string.Empty);
        if (succeeded)
            ReportFooterResult(text);
        else
            ReportFooterActivityFailure(text);
    }

    // Runs at the end of every Deploy All. The reconnect is unconditional because a partial deployment still replaced resources, and leaving the runtime on the previous stack turns into 404s.
    private void CompleteDeploy(DeployRunOutcome outcome, string timestamp, bool cancelled)
    {
        StopDeployElapsedTimer();

        var finishedAt = DateTimeOffset.Now;
        var elapsed = finishedAt - _deployStartedAt;
        string elapsedText = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";

        // Leads the header so the end of a run reads differently from the middle of one; the detail follows on the tooltip.
        string finished = _deployRunTally.Count(elapsed).FinishedLine("Deploy All", DisplayClock.Clock(finishedAt), cancelled);

        if (outcome.IsComplete)
        {
            // A skipped step is named rather than passed over; one that found Azure already matching is named apart, so it does not read as trouble.
            string skips = DeploySkipSummary.Clauses(outcome.Skipped.Select(skip => (skip.Title, skip.AlreadyMatched)));
            string summary = $"Deployment {timestamp} succeeded in {elapsedText}.{skips}";

            // Named as detail, not a failure: the machine's work is done and the reader's is not, so a green result stays green while saying what is outstanding.
            string? manual = outcome.AwaitingPerson.Count == 0
                ? null
                : $"Waiting on you: {string.Join(", ", outcome.AwaitingPerson.Select(waiting => waiting.Title))}. " +
                  "These steps cannot be automated. Each row says what to do and confirms itself against Azure once it is done.";

            // The status bar says it once, the run's time beside the counts; the deployment's name and "succeeded" stay in the deploy log's line.
            string footer = $"{finished}, in {elapsedText}.{skips}";
            ReportDeployOutcome(manual == null ? footer : $"{footer} {manual}", succeeded: true);
            AppendDeployLine(summary, DeployLineLevel.Success);

            if (manual != null)
                AppendDeployLine(manual, DeployLineLevel.Step);

            _log.Info($"Auto-deploy succeeded: timestamp={timestamp}; elapsed={elapsedText}; awaitingPerson={outcome.AwaitingPerson.Count}");
        }
        else if (!outcome.Started)
        {
            string reason = _deployStatus;
            ReportDeployOutcome(cancelled
                ? $"Deployment {timestamp} was cancelled before its first step. Nothing was changed."
                : $"Deployment {timestamp} did not start. Nothing was changed. {reason}", succeeded: false);
            AppendDeployLine("Deployment did not start; nothing was changed.", DeployLineLevel.Error);
            _log.Error($"Auto-deploy did not start: timestamp={timestamp}");
        }
        else
        {
            // Incomplete rather than failed: some resources exist and some do not, and the status
            // has to name which steps so the deployment can be finished a step at a time.
            string failedText = string.Join(", ", outcome.Failed.Select(failure => failure.Title));
            string summary = $"Deployment {timestamp} is INCOMPLETE after {elapsedText}. Failed: {failedText}.";

            if (outcome.NotAttempted.Count > 0)
                summary += $" Not attempted: {string.Join(", ", outcome.NotAttempted.Select(skip => skip.Title))}.";

            summary += DeploySkipSummary.Clauses(outcome.Skipped.Select(skip => (skip.Title, skip.AlreadyMatched)));

            // Listed here too, and still not among the failures. A run that failed elsewhere does
            // not change whose work this is.
            if (outcome.AwaitingPerson.Count > 0)
                summary += $" Waiting on you: {string.Join(", ", outcome.AwaitingPerson.Select(waiting => waiting.Title))}.";

            ReportDeployOutcome($"{finished}. {summary}", succeeded: false);
            AppendDeployLine(summary, DeployLineLevel.Error);
            AppendDeployLine("Re-run the failed step or steps individually against this timestamp to finish the deployment.", DeployLineLevel.Error);
            _log.Error($"Auto-deploy incomplete: timestamp={timestamp}; failed={failedText}");
        }

        SeedDeployHeaderFromLastResult();

        // Unconditional whenever steps ran, including a partial deployment. See the note above
        // CompleteDeploy: staying bound to the previous stack is the worse failure.
        if (outcome.Started)
        {
            _runtimeReconnectPending = true;
        }
    }

    // Remembers what each store was pointed at when last announced, so it is announced once rather than on every rebuild.
    private readonly Dictionary<string, string> _storeTargetsAnnounced = new(StringComparer.Ordinal);

    // Once per launch per store, and again only if the target moved, because every reconnect rebuilds the stores and would repeat an identical banner.
    private void NoteStoreReady(string store, string target)
    {
        if (_storeTargetsAnnounced.TryGetValue(store, out string? announced))
        {
            if (string.Equals(announced, target, StringComparison.Ordinal))
                return;

            _storeTargetsAnnounced[store] = target;
            _log.Info($"{store} moved: {target} (was {announced})");
            return;
        }

        _storeTargetsAnnounced[store] = target;
        _log.Info($"{store} initialized: {target}");
    }

    // Written inline rather than marshalled: AppLog is thread-safe, and deferring stamped lines with a later time and reordered deploy output.
    private void AppendDeployLine(string message, DeployLineLevel level)
    {
        if (level == DeployLineLevel.Error)
            _log.Error("Deploy: " + message);
        else
            _log.Info("Deploy: " + message);
    }

    private void StartDeployElapsedTimer()
    {
        _deployElapsedTimer ??= DispatcherQueue.CreateTimer();
        _deployElapsedTimer.Interval = TimeSpan.FromSeconds(1);
        _deployElapsedTimer.Tick -= DeployElapsedTimer_Tick;
        _deployElapsedTimer.Tick += DeployElapsedTimer_Tick;
        _deployElapsedTimer.Start();
        DeployElapsedTimer_Tick(_deployElapsedTimer, null);
    }

    private void StopDeployElapsedTimer()
    {
        _deployElapsedTimer?.Stop();
    }

    private void DeployElapsedTimer_Tick(DispatcherQueueTimer sender, object? args)
        => ShowDeployProgress();

    // The header and its bar while a run goes on, replacing "Values read" until the run ends; called each second and whenever a row moves.
    private void ShowDeployProgress()
    {
        if (!_isDeployRunning)
            return;

        var progress = _deployRunTally.Count(DateTimeOffset.Now - _deployStartedAt);
        SetDeployStatus(progress.RunningLine(_deployOperation));
        ShowDeployProgressBar(progress);
    }

    // The footer's bar fills with the rows done; the count is in the running line beside it.
    private void ShowDeployProgressBar(DeployRunProgress progress)
    {
        int total = Math.Max(1, progress.Total);
        SetFooterProgress((double)Math.Clamp(progress.Done, 0, total) / total);
    }
}
