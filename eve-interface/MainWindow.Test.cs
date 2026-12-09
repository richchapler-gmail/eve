using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Test;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace maas;

// After Update, eve builds and runs the suite as test.ps1 does: its progress on the footer, its outcome and every failure written to Logs as
// Type test, so the one page shows what ran and why it failed. A build whose tested source differs from the last one run runs on its own at start.
public sealed partial class MainWindow
{
    private const string TestedSourceSetting = "TestPage.TestedSource";
    private const string TestedTotalSetting = "TestPage.TestedTotal";
    // Whether the last run on the tested source passed, so a start that skips the tests still knows whether a deploy may follow.
    private const string TestedPassedSetting = "Test.TestedPassed";

    private readonly ConcurrentQueue<TestCaseResult> _testCasesArriving = new();
    private int _testCasesFinished;
    private DispatcherQueueTimer? _testProgressTimer;
    private Windows.Foundation.TypedEventHandler<DispatcherQueueTimer, object>? _testProgressTick;
    private CancellationTokenSource? _testRunCancellation;

    // Called once the window is up: a source the suite has not run on since it changed runs it, with Logs open to watch, and a build whose tests
    // pass deploys itself when what Deploy All publishes changed: eve-documentation/DECISIONS.md#decision-a-build-deploys-itself-when-what-it-publishes-changed
    private async Task TestThenDeployIfChangedAsync()
    {
        string? source = await Task.Run(RunTests.TestedSourceFingerprint);
        bool passed;
        if (source is not null && source != LocalSetting.Read(TestedSourceSetting))
        {
            ShowLogsOf(LogTypes.Test);
            passed = await RunTestsAsync();
        }
        else
            passed = LocalSetting.Read(TestedPassedSetting) == bool.TrueString;

        if (passed)
            await DeployIfChangedAsync();
    }

    private void CancelTestsButton_Click(object sender, RoutedEventArgs e) => _testRunCancellation?.Cancel();

    // A run after Update and a start-up run report alike: the footer while it runs, Logs for what it found; true only for a run that passed.
    private async Task<bool> RunTestsAsync()
    {
        if (_testRunCancellation is not null)
            return false;
        bool passed = false;

        _testRunCancellation = new CancellationTokenSource();
        CancelTestsButton.IsEnabled = true;
        int running = BeginFooterActivity("Starting the tests…");
        _testCasesArriving.Clear();
        _testCasesFinished = 0;

        int expected = int.TryParse(LocalSetting.Read(TestedTotalSetting), NumberStyles.Integer, CultureInfo.InvariantCulture, out int total) ? total : 0;
        SetFooterProgress(expected > 0 ? 0 : null);
        string stage = string.Empty;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void ShowLine() => UpdateFooterActivity(running, TestProgress.Line(stage, _testCasesFinished, expected, clock.Elapsed));
        StartTestProgress(ShowLine, expected);
        _log.Info("Test: started", LogTypes.Test);

        string? source = await Task.Run(RunTests.TestedSourceFingerprint);
        var descriptions = await Task.Run(RunTests.TestDescriptions);

        try
        {
            var outcome = await RunTests.RunAsync(
                line => DispatcherQueue.TryEnqueue(() => { stage = line; ShowLine(); }),
                finished => _testCasesArriving.Enqueue(finished),
                _testRunCancellation.Token);

            StopTestProgress();
            string took = ((int)clock.Elapsed.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            string verdict = TestRunSummary.Proclamation(outcome.Passed, $"{outcome.Line} at {DisplayClock.Clock(DateTimeOffset.Now)}, in {took}s.");
            if (outcome.Passed)
                ReportFooterResult(verdict);
            else
                ReportFooterActivityFailure(verdict);

            // Each failure its own row, its facts and reason whole in the row's detail; a build that never ran says its output's end instead.
            foreach (var failed in outcome.Cases.Where(result => result.Outcome == TestCaseOutcome.Failed))
                _log.Error(TestRunSummary.FailureLine(failed, descriptions.TryGetValue(ReadTestDescriptions.KeyOf(failed), out var metadata) ? metadata : null), LogTypes.Test);
            if (outcome.Cases.Count == 0 && outcome.Detail.Count > 0)
                _log.Error("Test: " + TestRunSummary.Capitalized(outcome.Line) + Environment.NewLine + string.Join(Environment.NewLine, outcome.Detail), LogTypes.Test);
            if (outcome.Passed)
                _log.Info($"Test: {outcome.Line}, in {took}s", LogTypes.Test);
            else
                _log.Error($"Test: {outcome.Line}, in {took}s", LogTypes.Test);

            // A known hole in a package is an error in Logs every run, and one that could not be checked is a warning, never read as clean.
            if (outcome.Packages is { } packages)
            {
                if (!packages.Checked)
                    _log.Warn(packages.Line, LogTypes.Test);
                else if (packages.Vulnerable.Count > 0)
                    _log.Error(packages.Line, LogTypes.Test);
                else
                    _log.Info(packages.Line, LogTypes.Test);
            }

            // Each governance category its own row: clean is INFO, anything found an ERROR naming where, so the record says what was held to every run.
            foreach (var category in outcome.Governance ?? Array.Empty<GovernanceResult>())
            {
                if (category.Clean)
                    _log.Info(category.Line, LogTypes.Test);
                else
                    _log.Error(category.Line, LogTypes.Test);
            }

            passed = outcome.Passed;
            if (source is not null && outcome.Cases.Count > 0)
            {
                LocalSetting.Write(TestedSourceSetting, source);
                LocalSetting.Write(TestedTotalSetting, outcome.Cases.Count.ToString(CultureInfo.InvariantCulture));
                LocalSetting.Write(TestedPassedSetting, outcome.Passed.ToString());
            }
        }
        catch (OperationCanceledException)
        {
            StopTestProgress();
            string cancelled = string.Create(CultureInfo.InvariantCulture, $"Test: cancelled after {_testCasesFinished:N0} tests");
            ReportFooterResult(cancelled);
            _log.Info(cancelled, LogTypes.Test);
        }
        finally
        {
            CompleteFooterActivity(running);
            SetFooterProgress(null);
            _testRunCancellation.Dispose();
            _testRunCancellation = null;
            CancelTestsButton.IsEnabled = false;
        }
        return passed;
    }

    // Cases arrive on dotnet's thread; the footer counts them twice a second rather than once per case.
    private void StartTestProgress(Action showLine, int expected)
    {
        _testProgressTimer ??= DispatcherQueue.CreateTimer();
        _testProgressTimer.Interval = TimeSpan.FromMilliseconds(500);
        _testProgressTick = (_, _) =>
        {
            while (_testCasesArriving.TryDequeue(out _))
                _testCasesFinished++;
            showLine();
            if (expected > 0)
                SetFooterProgress(Math.Min(1, (double)_testCasesFinished / expected));
        };
        _testProgressTimer.Tick += _testProgressTick;
        _testProgressTimer.Start();
        showLine();
    }

    private void StopTestProgress()
    {
        if (_testProgressTimer is not null)
        {
            _testProgressTimer.Stop();
            if (_testProgressTick is not null)
                _testProgressTimer.Tick -= _testProgressTick;
        }
        _testProgressTick = null;
        while (_testCasesArriving.TryDequeue(out _))
            _testCasesFinished++;
    }
}
