using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas;

// Trials under Evaluations: one evaluation at a time, its trials to check and run, each opening to its questions, sessions, conversations and turns.
// The list of evaluations collapses beside it; runs are read under Runs.
public sealed partial class MainWindow
{
    private string? _authorEvaluationId;
    // Which trials, questions and turns are open, by their path such as "1/3", so a redraw keeps them open; cleared when another evaluation is selected.
    private readonly HashSet<string> _authorOpen = new(StringComparer.Ordinal);

    // How many runs an evaluation had when the owner opened the box standing in for its next one, so only the run written after it takes its
    // place.
    private readonly Dictionary<string, int> _authorRunsBeforeStandIn = new(StringComparer.Ordinal);

    // The evaluation whose trials are being queued, and which of them, so only those read QUEUING.
    private (string Id, IReadOnlyList<MemoryParameter> Trials, string RunOrder)? _authorQueueing;

    // True from the press of play until the run is queued and its job started in Azure.

    private readonly HashSet<string> _authorLatestRunReading = new(StringComparer.Ordinal);

    // A benchmark evaluation's questions as read from the benchmark, by evaluation id and version, so reselecting it does not read them again.
    private readonly Dictionary<string, IReadOnlyList<EvaluationBox>> _authorBenchmarkQuestions = new(StringComparer.Ordinal);
    // Why an evaluation's questions could not be read, by BenchmarkKey, so Conversation says so rather than reading for good.
    private readonly Dictionary<string, string> _authorBenchmarkProblems = new(StringComparer.Ordinal);

    // Each benchmark question's turns that hold the answer, by question id, read with the questions, so a challenge's chain starts where the answer was said.
    private readonly Dictionary<string, IReadOnlyList<EvidenceTurn>> _authorEvidenceTurns = new(StringComparer.Ordinal);

    private static readonly Color AuthorBorderColor = Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF);
    private static readonly Color AuthorSelectedColor = Color.FromArgb(0xFF, 0x1F, 0x44, 0x66);
    private static readonly Color AuthorHeadingColor = Color.FromArgb(0xFF, 0x11, 0x18, 0x27);
    private static readonly Color AuthorDetailColor = Color.FromArgb(0xFF, 0x6B, 0x72, 0x80);
    private static readonly Color AuthorHoverColor = Color.FromArgb(0xFF, 0xF3, 0xF4, 0xF6);
    private static readonly Color AuthorDarkDetailColor = Color.FromArgb(0xFF, 0xD6, 0xE2, 0xEE);
    private static readonly Color AuthorFailedColor = Color.FromArgb(0xFF, 0xB9, 0x1C, 0x1C);
    private static readonly Color AuthorHeldColor = Color.FromArgb(0xFF, 0x15, 0x80, 0x3D);
    private static readonly Color AuthorSelectedHoverColor = Color.FromArgb(0xFF, 0x2A, 0x55, 0x80);

    // The list is redrawn whenever an evaluation is read again, so the selection is kept by id and found again, else the first is selected.
    private void SelectAuthorEvaluation()
    {
        if (_evaluations.Count == 0)
        {
            DrawAuthorDetail(null);
            return;
        }

        int index = _authorEvaluationId is null ? -1 : IndexOfEvaluationCard(_authorEvaluationId);
        EvaluationsListView.SelectedIndex = index >= 0 ? index : 0;
    }

    // In the order the list was read, newest created first, which nothing on the page changes.
    // The evaluation chosen in the side bar alone, once one is chosen.
    private List<EvaluationCard> OrderedEvaluationCards() => SelectedEvaluationCards(_evaluations.ToList());

    private const int AuthorPageSize = 10;
    private int _authorPage;

    private static readonly Color AuthorCardColor = Color.FromArgb(0xFF, 0x0E, 0x27, 0x40);
    private static readonly Color AuthorCardDetailColor = Color.FromArgb(0xFF, 0xC8, 0xD6, 0xE5);



    // Selecting draws nothing new: every card is drawn open, and the selection only names the evaluation a save or a delete returns to.
    private void EvaluationsListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EvaluationsListView.SelectedItem is EvaluationCard card)
            _authorEvaluationId = card.Evaluation.Id;
        DrawAuthorDetail(null);
    }

    // Every evaluation is a dark card, newest created first, a page at a time, each open to its trials with its own edit, delete and play.
    // The argument is kept for the callers that name the card that changed; every card on the page is drawn either way.
    private void DrawAuthorDetail(EvaluationCard? changed)
    {
        EvaluationDetailPanel.Children.Clear();
        var ordered = OrderedEvaluationCards();
        if (ordered.Count == 0)
            EvaluationDetailPanel.Children.Add(AuthorText("No evaluation yet; New Evaluation starts one.", StyleSizes.Body, AuthorDetailColor));
        else
        {
            int pages = (ordered.Count + AuthorPageSize - 1) / AuthorPageSize;
            _authorPage = Math.Clamp(_authorPage, 0, pages - 1);

            foreach (var shown in ordered.Skip(_authorPage * AuthorPageSize).Take(AuthorPageSize))
                EvaluationDetailPanel.Children.Add(AuthorOpenCard(shown, AuthorTrials(shown)));

            if (pages > 1)
                EvaluationDetailPanel.Children.Add(AuthorPager(pages));
        }

        // The other pages of the Evaluations group draw from the same runs, so they redraw whenever this page does, even with no evaluation
        // left, or a deleted one's runs stay on History.
        // Each page draws on its own, so one that throws leaves the others drawn and says why in Logs; a History drawn blank hid its buttons.
        DrawEvaluatePage("Evaluation", DrawHistoryPage);
        DrawEvaluatePage("Run", DrawRunPage);
        DrawEvaluatePage("Conversation", DrawConversationPage);
        UpdateBreadcrumb();
    }

    private void DrawEvaluatePage(string page, Action draw)
    {
        try
        {
            draw();
        }
        catch (Exception ex)
        {
            _log.Error($"{page} could not be drawn: {ex}");
        }
    }

    private FrameworkElement AuthorOpenCard(EvaluationCard card, StackPanel trials)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(AuthorHeader(card));
        body.Children.Add(trials);
        var badge = _authorRuns.TryGetValue(card.Evaluation.Id, out var read) && read.Runs.Count > 0 ? RunBadge(card, read.Runs[0]) : null;
        var cardBox = new Border { Background = new SolidColorBrush(AuthorCardColor), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 14), Child = body }.WithCornerBadge(badge);
        // The card runs to the page's edge, so it gives up the badge's overhang there, or the page cuts the badge off.
        cardBox.Margin = new Thickness(cardBox.Margin.Left, cardBox.Margin.Top, cardBox.Margin.Right + CornerBadge.OverhangRight, cardBox.Margin.Bottom);
        return cardBox;
    }

    private StackPanel AuthorPager(int pages)
    {
        var pager = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var previous = StandardButtons.Create("\uE76B", "Previous", "Previous page");
        previous.IsEnabled = _authorPage > 0;
        previous.Click += (_, _) => { _authorPage--; DrawAuthorDetail(null); };
        var next = StandardButtons.Create("\uE76C", "Next", "Next page");
        next.IsEnabled = _authorPage + 1 < pages;
        next.Click += (_, _) => { _authorPage++; DrawAuthorDetail(null); };
        var label = AuthorText($"Page {(_authorPage + 1).ToString(CultureInfo.InvariantCulture)} of {pages.ToString(CultureInfo.InvariantCulture)}", StyleSizes.Body, AuthorDetailColor, selectable: false);
        label.VerticalAlignment = VerticalAlignment.Center;
        pager.Children.Add(previous);
        pager.Children.Add(label);
        pager.Children.Add(next);
        return pager;
    }

    // One run of an evaluation as the card draws it: its trials, its questions with each trial's answer, and each trial's spend, answers and judge apart.
    // Record is the run's own latest row in Runs, null for a run played before that table.
    private sealed record AuthorRun(RunSummary Run, IReadOnlyList<RunQuestion> Questions, IReadOnlyDictionary<string, (decimal Answers, decimal Judge)> Spent, RunRow? Record = null,
        IReadOnlyDictionary<string, maas.Data.TrialStepRow[]>? Steps = null)
    {
        // Each question user's whole history in estimated tokens, what full context would have sent; empty until read.
        public IReadOnlyDictionary<string, int> HistoryTokens { get; init; } = new Dictionary<string, int>();

        // Each answered question's verdict, packed tokens and history tokens, for token reduction.
        public IReadOnlyList<(bool? Accurate, int Packed, int History)> TokenPairs()
            => Questions.SelectMany(question => question.Answers.Select(answer => (answer.BenchmarkPassed, TokenReduction.Estimate(answer.PackedPrompt),
                HistoryTokens.TryGetValue(LongMemEvalHistory.UserIdFor(answer.TrialId, question.QuestionId), out int history) ? history : 0))).ToArray();

        public IReadOnlyList<maas.Data.TrialStepRow> StepsOf(string trialId)
            => Steps is not null && Steps.TryGetValue(trialId, out var own) ? own : Array.Empty<maas.Data.TrialStepRow>();

        public IReadOnlyList<RunAnswer> AnswersOf(string trialId)
            => Questions.SelectMany(question => question.Answers).Where(answer => answer.TrialId == trialId).ToArray();

        public (decimal Answers, decimal Judge) SpentOf(string trialId)
            => Spent.TryGetValue(trialId, out var spent) ? spent : (0m, 0m);

        // The note on why the passes differ is judging too, so its cost rides with the judge's in the run's and the evaluation's totals.
        public (decimal Answers, decimal Judge) SpentAll
            => (Run.Trials.Sum(trial => SpentOf(trial.TrialId).Answers), Run.Trials.Sum(trial => SpentOf(trial.TrialId).Judge) + (Record?.NoteCostUsd ?? 0m));
    }

    // A run still playing has a Cancel beside its line, outside the line's own button so a press never also expands it.
    private FrameworkElement AuthorRunLineWithCancel(EvaluationCard card, AuthorRun? run, Button toggle)
    {
        if (run is null || TrialStatuses.IsFinished(run.Run.Status))
            return toggle;

        var cancel = StandardButtons.Small("\uE711", "Cancel", $"Cancel {run.Run.RunId}: every trial of it not yet finished stops");
        cancel.VerticalAlignment = VerticalAlignment.Top;
        cancel.Margin = new Thickness(12, 0, 0, 0);
        cancel.Click += async (_, _) =>
        {
            cancel.IsEnabled = false;
            if (await CancelTrialsAsync(run.Run.Trials, line => SetFooterPageLine(AppTab.Evaluations, line), line => SetFooterPageLine(AppTab.Evaluations, line)).ConfigureAwait(true) is not null)
            {
                _authorRuns.Remove(card.Evaluation.Id);
                DrawAuthorDetail(card);
            }
            else
                cancel.IsEnabled = true;
        };

        var line = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(cancel, 1);
        line.Children.Add(toggle);
        line.Children.Add(cancel);
        return line;
    }

    // Every run of each evaluation, newest first, by evaluation id, read again while the newest is unfinished.
    private readonly Dictionary<string, (IReadOnlyList<AuthorRun> Runs, DateTimeOffset ReadAt)> _authorRuns = new(StringComparer.Ordinal);

    // The evaluation's runs, newest first, each a white box of its trials; the newest box holds every trial the evaluation records, with its own delete and play.
    // With no run yet there is one box of pending trials.
    private StackPanel AuthorTrials(EvaluationCard card)
    {
        var boxes = new StackPanel { Spacing = 0 };
        var evaluation = card.Evaluation;
        IReadOnlyList<EvaluationBox>? benchmarkQuestions = null;
        if (evaluation.Benchmark is not null && !_authorBenchmarkQuestions.TryGetValue(BenchmarkKey(evaluation), out benchmarkQuestions))
        {
            benchmarkQuestions = [];
            _ = ReadAuthorBenchmarkQuestionsAsync(card);
        }

        bool known = _authorRuns.TryGetValue(evaluation.Id, out var read);
        IReadOnlyList<AuthorRun> runs = known ? read.Runs : Array.Empty<AuthorRun>();
        ReadAuthorRunsWhenDue(card);

        var structure = EvaluationStructure.Build(evaluation, evaluation.PlayedTrials, benchmarkQuestions);

        // A run being queued is drawn as the next run at once, so its badges never spin on the run before it.
        // It names its order from the press, Parallel included, so the run says how it plays before any trial is written.
        bool queuingHere = _authorQueueing is { } queueing && queueing.Id == evaluation.Id;
        if (queuingHere)
            boxes.Children.Add(AuthorRunBox(card, structure, null, runs.Count + 1, $"Run {(runs.Count + 1).ToString(CultureInfo.InvariantCulture)} · {RunOrders.Word(_authorQueueing!.Value.RunOrder)}", listsEveryTrial: false, queuing: true));

        if (runs.Count == 0)
        {
            if (!queuingHere)
                boxes.Children.Add(AuthorRunBox(card, structure, null, runs.Count, known ? "Not run yet" : "Reading the runs…", listsEveryTrial: true));
            return boxes;
        }

        // Once the queued run is written, whatever the owner opened in its stand-in, the run and each pass in it, opens in the run in its
        // place, and nothing of the stand-in is left open for the next run's.
        string pendingPath = $"{evaluation.Id}/pending";
        if (!queuingHere && _authorRunsBeforeStandIn.TryGetValue(evaluation.Id, out int before) && runs.Count > before)
        {
            foreach (string path in AuthorOpenPaths.Moved(_authorOpen, pendingPath, $"{evaluation.Id}/{runs[0].Run.RunId}"))
                _authorOpen.Add(path);
            _authorOpen.RemoveWhere(path => AuthorOpenPaths.IsUnder(path, pendingPath));
            _authorRunsBeforeStandIn.Remove(evaluation.Id);
        }

        for (int index = 0; index < runs.Count; index++)
            boxes.Children.Add(AuthorRunBox(card, structure, runs[index], runs.Count - index, null, listsEveryTrial: index == 0 && !queuingHere));
        return boxes;
    }

    // "Run 2 · Started: 11-07 10:01 CST" on the left; the run's score line, cost first and each memory's own score, then its badge on the right.
    private FrameworkElement AuthorRunBox(EvaluationCard card, EvaluationBox structure, AuthorRun? run, int number, string? heading, bool listsEveryTrial, bool queuing = false)
    {
        var box = new StackPanel { Spacing = 8 };
        string title = heading ?? AuthorRunHeading(run!, number);
        var titleText = AuthorText(title, StyleSizes.SectionHeading, AuthorHeadingColor, selectable: false);
        // A run's heading is bold; a line standing in for one, "Reading the runs…", is plain.
        titleText.FontWeight = run is null && !queuing ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;

        // Every box, a run or the one standing in for a run not yet written, expands and collapses only when the owner presses its line, and starts
        // collapsed. eve-documentation/DECISIONS.md#decision-the-trials-page-expands-only-on-a-press-and-scores-each-memory-apart
        string runPath = $"{card.Evaluation.Id}/{run?.Run.RunId ?? "pending"}";
        // No spacing of its own: every box under a run keeps the same room below it, badged or not, so the gaps match.
        var trialsPanel = new StackPanel { Spacing = 0 };
        bool open = _authorOpen.Contains(runPath);
        var chevron = new FontIcon { Glyph = AuthorChevron(open), FontSize = StyleSizes.Body, Foreground = new SolidColorBrush(AuthorDetailColor), VerticalAlignment = VerticalAlignment.Center };
        // The run's badge, the same one a trial and the evaluation show, so a collapsed run says whether it is still moving. Level with the
        // run's heading rather than centred on its two lines.
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Top };
        Controls.StatusBadge? runBadge = null;
        if (run is not null)
        {
            right.Children.Add(AuthorScoreLine(AuthorScoresOnceDone(AuthorRunScores(card, run), TrialStatuses.IsFinished(run.Run.Status)), StyleSizes.SectionHeading, AuthorHeadingColor, AuthorDetailColor));
            runBadge = RunBadge(card, run);
        }
        else if (queuing)
            runBadge = StatusBadgeFor(null, queuing: true);
        // The models sit on a smaller line under the heading, so neither is cut off beside the run's scores.
        var headingPanel = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { titleText } };
        string models = run is null ? string.Empty : AuthorRunModels(run.Run.Trials);
        if (models.Length > 0)
            headingPanel.Children.Add(AuthorText(models, AuthorCaptionSize(StyleSizes.SectionHeading), AuthorDetailColor, selectable: false));
        right.Children.Add(chevron);
        var runLine = AuthorRow(headingPanel, right);
        var toggle = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = runLine
        };
        trialsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        toggle.Click += (_, _) =>
        {
            bool opening = trialsPanel.Visibility != Visibility.Visible;
            trialsPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = AuthorChevron(opening);
            if (opening)
                _authorOpen.Add(runPath);
            else
                _authorOpen.Remove(runPath);

        };
        box.Children.Add(AuthorRunLineWithCancel(card, run, toggle));
        box.Children.Add(trialsPanel);

        var evaluation = card.Evaluation;
        var played = evaluation.PlayedTrials;
        // The newest box lists every trial the evaluation records; an older one only the trials that run played.
        var trials = structure.Children.Select((trial, index) => (Box: trial, Memory: played[index]))
            .Where(pair => listsEveryTrial || run is null || run.Run.Trials.Any(row => row.MemoryType == EvaluationWords.MemoryType(pair.Memory)))
            .ToArray();
        IReadOnlyList<EvaluationBox> asked = trials.Length > 0 ? trials[0].Box.Children : [];
        // The challenge and the Analysis read the whole run, so neither is drawn until it finishes.
        bool finished = run is not null && TrialStatuses.IsFinished(run.Run.Status);

        // Under the run, Questions, then a box for each memory, Persistent first, holding its passes, Persistent's opening with the challenge; then
        // Comparison.
        var memoryPanels = new Dictionary<MemoryParameter, StackPanel>();
        foreach (var (_, memory) in trials.OrderBy(pair => pair.Memory == MemoryParameter.None ? 1 : 0))
        {
            var memoryPanel = new StackPanel { Spacing = 0 };
            if (memory != MemoryParameter.None && finished && run is not null && AuthorChallengeBox(card, run, asked, $"{runPath}/challenge") is { } challengeBox)
            {
                challengeBox.Margin = new Thickness(0, 0, 0, 8);
                memoryPanel.Children.Add(challengeBox);
            }
            memoryPanels[memory] = memoryPanel;
            trialsPanel.Children.Add(AuthorMemoryBox(card, run, memory, $"{runPath}/memory/{EvaluationWords.MemoryType(memory)}", memoryPanel));
        }
        // No box per pass under a memory: Run shows each question's response and score, and Conversation its history.

        // A run's questions are a page of their own under Evaluations, not a box here.
        if (finished)
            trialsPanel.Children.Add(AuthorUnbadged(AuthorAnalysisBox(card, run, $"{runPath}/analysis")));

        // Tight above and below, as the hanging badge keeps its own room at the foot. Even above and below when no badge keeps room at the foot,
        // so a one-line box sits centred.
        return new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(6), Padding = runBadge is null ? new Thickness(12, 6, 12, 6) : new Thickness(12, 6, 12, 2), Child = box }.WithCornerBadge(runBadge);
    }

    // Each memory's trials, one per pass, with their answers in question order: the Analysis and every question's result read the same passes.
    private static (string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)[] AuthorPassesOf(EvaluationCard card, AuthorRun run)
        => card.Evaluation.PlayedTrials
            .SelectMany(memory => run.Run.Trials
                .Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory))
                .OrderBy(trial => trial.RunNumber)
                .Select(trial => (Memory: EvaluationWords.MemoryShortName(memory), Pass: Math.Max(1, trial.RunNumber), Answers: run.AnswersOf(trial.TrialId))))
            .ToArray();

    // The run's analysis as white lines on its blue box, as Questions holds its questions: each says its finding on one line and expands to its
    // working. Null with nothing judged.
    private StackPanel? AuthorRunSummary(EvaluationCard card, AuthorRun run, string path, StackPanel reportButtons)
    {
        var lines = new StackPanel { Spacing = 6 };
        // Copy and Save sit in the bottom right of the comparison's white box, taking no line of their own. With no comparison they lead the
        // Analysis instead.
        reportButtons.HorizontalAlignment = HorizontalAlignment.Right;
        reportButtons.VerticalAlignment = VerticalAlignment.Bottom;
        bool placed = false;
        var byMemory = AuthorAccuracyByMemory(card, run);

        // Every number on the run, worked: each answer's points and how they make its score, then each memory's score and accuracy over the passes.
        var passes = AuthorPassesOf(card, run);
        var working = RunWorking.Rows(passes, RunWorking.QuestionLabels(run.Questions));
        if (working.Count > 0)
        {
            var byName = passes.GroupBy(pass => pass.Memory).ToArray();
            string scores = string.Join(" · ", byName.Select(memory =>
            {
                var points = memory.SelectMany(pass => pass.Answers).Where(answer => answer.Composite is not null).Select(answer => (double)answer.Composite!.Value).ToArray();
                return points.Length == 0 ? $"{memory.Key} unscored" : $"{memory.Key} {ResponseJudge.OutOfTen(points.Average()).ToString("0.0", CultureInfo.InvariantCulture)}";
            }));
            lines.Children.Add(AuthorLine("Scores", scores, $"{path}/scores", dark: false, () =>
            {
                // Each memory a line of its means, opening to its passes, each pass a line of its means opening to its answers by question.
                var memories = new StackPanel { Spacing = 6 };
                foreach (var memory in byName)
                {
                    var memoryRows = working.Where(row => row.Memory == memory.Key).ToArray();
                    string arithmetic = RunWorking.ScoreLine(memory.Key, memory.SelectMany(pass => pass.Answers));
                    memories.Children.Add(AuthorLine(memory.Key, RunWorking.MeanLine(RunWorking.Mean(memory.Key, memoryRows)), $"{path}/scores/{memory.Key}", dark: false, () =>
                    {
                        var passPanel = new StackPanel { Spacing = 6 };
                        passPanel.Children.Add(AuthorSummaryNote(arithmetic));
                        foreach (int pass in memoryRows.Select(row => row.Pass).Distinct().Order())
                        {
                            var passRows = memoryRows.Where(row => row.Pass == pass).ToArray();
                            string passPath = $"{path}/scores/{memory.Key}/{pass.ToString(CultureInfo.InvariantCulture)}";
                            passPanel.Children.Add(AuthorLine($"Pass {pass.ToString(CultureInfo.InvariantCulture)}", RunWorking.MeanLine(RunWorking.Mean(memory.Key, passRows)), passPath, dark: false, () => AuthorWorkingTable(passRows)));
                        }
                        return passPanel;
                    }));
                }
                return memories;
            }));
            // Every line of the analysis expands, so each starts at the same place after its caret.
            var variability = byName.Select(memory => RunVariability.Line(memory.Key, memory.OrderBy(pass => pass.Pass).Select(pass => pass.Answers).ToArray())).ToArray();
            lines.Children.Add(AuthorLine("Variability", string.Join(" · ", variability), $"{path}/variability", dark: false, () =>
            {
                var panel = new StackPanel { Spacing = 2 };
                foreach (string line in variability)
                    panel.Children.Add(AuthorSummaryNote(line));
                return panel;
            }));
        }

        if (byMemory.Any(memory => memory.Accuracy.Percent is not null))
        {
            string accuracy = string.Join(" · ", byMemory.Select(memory => $"{memory.Name} {BenchmarkAccuracy.Text(memory.Accuracy)}"));
            if (byMemory.Length == 2 && BenchmarkAccuracy.PointsOver(byMemory[1].Accuracy, byMemory[0].Accuracy, byMemory[0].Name) is { Length: > 0 } points)
                accuracy += $" · {byMemory[1].Name} {points}";
            // Accuracy ahead of Scores, the comparison going ahead of both.
            lines.Children.Insert(0, AuthorLine("Accuracy", accuracy, $"{path}/accuracy", dark: false, () =>
            {
                var panel = new StackPanel { Spacing = 2 };
                foreach (var memory in passes.GroupBy(pass => pass.Memory))
                    panel.Children.Add(AuthorSummaryNote(RunWorking.AccuracyLine(memory.Key, memory.Select(pass => (IEnumerable<RunAnswer>)pass.Answers))));
                panel.Children.Add(AuthorSummaryNote("By LongMemEval's own yes or no for each answer, asked in the same judge call and counted apart from the points."));
                return panel;
            }));

            string setting = card.Evaluation.Benchmark?.Flavor ?? string.Empty;
            string model = run.Run.Trials.Select(trial => trial.Model).FirstOrDefault(id => id.Length > 0) ?? string.Empty;
            var ranked = AccuracyRanking.Rank(byMemory, model, setting);
            string standing = AccuracyRanking.Standing(ranked);
            // First, as the line worth most. One box per benchmark the evaluation draws from, each ranked among that benchmark's own published
            // results.
            string benchmark = PublishedResults.BenchmarkOf(setting);
            lines.Children.Insert(0, AuthorLine("Comparisons", $"{benchmark}: {standing}", $"{path}/published", dark: false, () =>
            {
                var boxes = new StackPanel { Spacing = 4 };
                boxes.Children.Add(AuthorLine(benchmark, standing, $"{path}/published/{benchmark}", dark: false, () =>
                {
                    // What the settings, n and the model index mean is the table's tooltip, not three rows under it.
                    var table = AuthorRankingTable(ranked);
                    ToolTipService.SetToolTip(table, string.Join("\n\n",
                        benchmark == LongMemEvalEvaluation.BenchmarkName
                            ? "Oracle answers from the evidence sessions only; S reads the whole history, about 115k tokens. n is the questions asked, each pass of MaaS's one replicate of them."
                            : "Each result is its study's LLM-as-a-Judge accuracy on the benchmark's answered questions, as the study reports it.",
                        AccuracyRanking.ModelIndexNote,
                        "The studies' baseline is full context, which here is Ephemeral Threaded; this run's comparison is against Ephemeral, unthreaded."));
                    return new Grid { Children = { table, reportButtons } };
                }));
                return boxes;
            }));
            placed = true;
        }

        if (run.Record is { Note.Length: > 0 } record)
        {
            var bullets = RunNote.Bullets(record.Note);
            string headers = bullets.Count == 0 ? record.Note : string.Join(" · ", bullets.Select(bullet => bullet.Header));
            lines.Children.Add(AuthorLine("Why the passes differ", headers, $"{path}/note", dark: false, () =>
            {
                if (bullets.Count == 0)
                    return AuthorSummaryText(record.Note);
                // Two columns, what differs and why, one row each.
                var table = new Grid { ColumnSpacing = 14, RowSpacing = 3 };
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int index = 0; index < bullets.Count; index++)
                {
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var header = AuthorText(bullets[index].Header, StyleSizes.Body, AuthorHeadingColor, selectable: false);
                    header.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    var sentence = AuthorText(bullets[index].Sentence, StyleSizes.Body, AuthorHeadingColor);
                    Grid.SetRow(header, index);
                    Grid.SetRow(sentence, index);
                    Grid.SetColumn(sentence, 1);
                    table.Children.Add(header);
                    table.Children.Add(sentence);
                }
                return table;
            }));
        }

        if (lines.Children.Count == 0)
            return null;
        if (!placed)
            lines.Children.Insert(0, reportButtons);
        return lines;
    }

    // A run's blue box, its heading at the left and the given line at the right, expanding and collapsing only when pressed; light draws it white,
    // so boxes alternate with what holds them.
    private Border AuthorTitledBox(string heading, FrameworkElement right, string path, StackPanel content, double size = 13, bool light = false)
    {
        bool open = _authorOpen.Contains(path);
        content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var ink = light ? AuthorHeadingColor : Colors.White;
        var chevron = new FontIcon { Glyph = AuthorChevron(open), FontSize = size - 2, Foreground = new SolidColorBrush(ink), VerticalAlignment = VerticalAlignment.Center };
        var title = AuthorText(heading, size, ink, selectable: false);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        right.VerticalAlignment = VerticalAlignment.Center;
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { chevron, title } };
        return AuthorExpandBox(left, chevron, right, path, content, light);
    }


    // Each run's challenge once the judge has said it, and the runs being asked, held for the window so the redraw every ten seconds keeps them.
    private readonly Dictionary<string, ChallengeRecord> _challenges = new(StringComparer.Ordinal);
    private readonly HashSet<string> _challengesAsking = new(StringComparer.Ordinal);

    // Runs whose kept challenge has been looked for this window, so a finished run is read back or asked once, not every ten seconds.
    private readonly HashSet<string> _challengesLooked = new(StringComparer.Ordinal);

    // Why a run's challenge could not be asked, said in the box itself, since the page's status line is rewritten by every read.
    private readonly Dictionary<string, string> _challengeProblems = new(StringComparer.Ordinal);

    // A contested question is never the worst response, unless the evaluation named it on purpose.
    private IReadOnlyCollection<string>? AuthorLeftOut(EvaluationCard card)
        => ContestedQuestionsTable.Skips(card.Evaluation) ? _contestedQuestionIds : null;

    // Worst Response, the one problem worth fixing first: the judge's headline on its line, Problem with Fix inside it, the Chain of Evidence and
    // the question that shows it best; null until something is judged.
    private Border? AuthorChallengeBox(EvaluationCard card, AuthorRun run, IReadOnlyList<EvaluationBox> asked, string path, bool withEvidence = true)
    {
        // A kept answer is drawn against the questions it was asked about, even one contested since, so its evidence question stays its own.
        var lowest = WorstOffenders.Of(run.Questions, AuthorPassesOf(card, run), leaveOut: _challenges.ContainsKey(run.Run.RunId) ? null : AuthorLeftOut(card));
        if (lowest.Count == 0)
            return null;
        string runId = run.Run.RunId;
        bool asking = _challengesAsking.Contains(runId);
        // While the judge is asked the last answer goes, so nothing old reads as new.
        if (asking)
        {
            var waiting = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children =
            {
                new ProgressRing { IsActive = true, Width = 18, Height = 18 },
                AuthorText("Following each answer's chain and asking the judge what they share…", StyleSizes.SectionHeading, AuthorHeadingColor, selectable: false)
            } };
            var waitingBox = new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 10, 12, 10), Child = waiting };
            return AuthorTitledBox("Worst Response", AuthorText("asking the judge", StyleSizes.Body, AuthorHeadingColor, selectable: false), path, new StackPanel { Spacing = 8, Children = { waitingBox } }, size: StyleSizes.Body, light: true);
        }

        bool known = _challenges.TryGetValue(runId, out var said);
        Button? shareButton = null;
        // Find only while a run has no answer, since every finished run is asked once on its own.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        if (!known)
        {
            var find = StandardButtons.Create("\uE721", "Find", $"Find the worst response: one call on the run's judge model, reading the {lowest.Count} lowest answers");
            find.Click += async (_, _) => await FindChallengeAsync(card, run, lowest);
            buttons.Children.Add(find);
        }
        // The judge names the question that best shows the challenge and writes its chain; the app's trace is only what the judge reads.
        var (judgedLabel, chain) = known ? ChallengeAssessment.Chain(said!.Reply) : (string.Empty, (IReadOnlyList<ChainLink>)[]);
        var evidence = lowest.FirstOrDefault(result => result.Label == judgedLabel) ?? lowest[0];
        string evidenceLine = string.Create(CultureInfo.InvariantCulture,
            $"Evidence: {evidence.Label} · {evidence.Memory} · score {evidence.Score:0.0} · LongMemEval {evidence.Passed} of {evidence.Judged} passed · {evidence.QuestionType}");
        if (known)
        {
            // The challenge as it reads, ready to paste: the judge's words, the evidence question and its chain.
            var share = StandardButtons.Create("\uE8C8", "Copy", "Copy the challenge, its evidence question and that question's chain of evidence, as Markdown");
            string shared = ChallengeAssessment.ShareText(run.Run.RunId, card.DisplayName, said!, evidenceLine, EvidenceChain.Lines(chain));
            share.Click += (sender, _) => CopyTextToClipboard(shared, "the challenge", sender);
            shareButton = share;
        }

        var reasons = new StackPanel { Spacing = 4 };
        // Problem leads, dark blue with white letters, and the headline is not said again, as the box's own line already says it.
        FrameworkElement? problemLine = null;
        string? problemText = null, fixText = null;
        var assessment = new TextBlock { FontSize = StyleSizes.SectionHeading, Foreground = new SolidColorBrush(AuthorHeadingColor), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (known)
        {
            // A challenge kept before the everyday words were asked for has none until Ask again, so nothing stands in for them. Labelled as Problem,
            // Fix and Also are, so every piece of the challenge says what it is.
            if (ChallengeAssessment.Plain(said!.Reply) is { Length: > 0 } plain)
                reasons.Children.Add(AuthorRoundedLine(null, "What happened", plain, AuthorSelectedColor));
            // An older reply without labels reads as its Fix.
            (problemText, fixText) = ChallengeAssessment.ProblemAndFix(said!.Fix);
        }
        else if (_challengeProblems.TryGetValue(runId, out string? problem))
            assessment.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "The challenge could not be asked: " + problem, Foreground = new SolidColorBrush(AuthorFailedColor) });
        else
            assessment.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ChallengeAssessment.NotYet });

        // The evidence line goes only into what Copy shares; on the page the chain and the question under it say the same. Fix sits inside Problem, a
        // box within its box.
        if (problemText is not null)
            problemLine = AuthorDarkLine("Problem", problemText, fixText is null ? null : AuthorRoundedLine(null, "Fix", fixText, AuthorSelectedColor, size: StyleSizes.Hint), shareButton);
        else if (fixText is not null)
            reasons.Children.Insert(0, AuthorRoundedLine(null, "Fix", fixText, AuthorSelectedColor, size: StyleSizes.Hint));
        var body = new StackPanel { Spacing = 8 };
        // The devil's advocate first, on the question Worst Response picked: is its expected answer worth chasing at all.
        if (known && (said!.Verdicts?.FirstOrDefault(verdict => verdict.Label == evidence.Label) ?? said.Verdicts?.FirstOrDefault()) is { } advocated)
            body.Children.Add(AuthorDevilsAdvocate(advocated, $"{path}/advocate"));
        FrameworkElement lead = problemLine ?? (assessment.Inlines.Count > 0 ? assessment : new StackPanel());
        // Copy sits inside the Problem box, so the box runs the full width.
        if (problemLine is null && shareButton is not null)
            buttons.Children.Insert(0, shareButton);
        body.Children.Add(buttons.Children.Count > 0 ? AuthorRow(lead, buttons) : lead);
        if (problemLine is not null && assessment.Inlines.Count > 0)
            body.Children.Add(assessment);
        if (reasons.Children.Count > 0)
            body.Children.Add(reasons);
        if (chain.Count > 0)
            body.Children.Add(AuthorChain(chain, $"{path}/chain"));
        // Worst Response's page draws the question above, so its box leaves it out rather than draw it twice.
        if (withEvidence)
            body.Children.Add(AuthorEvidence(card, run, asked, evidence, $"{path}/evidence"));
        var white = new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 10, 12, 10), Child = body };
        string line = known && said!.Headline.Length > 0 ? said.Headline : ChallengeAssessment.NotYetShort;
        // White on Persistent's blue; inside it the white box needs no edge of its own.
        white.Padding = new Thickness(0);
        // Named for what it is, the answer worth fixing first.
        return AuthorTitledBox("Worst Response", AuthorText(line, StyleSizes.Body, AuthorHeadingColor, selectable: false), path, new StackPanel { Spacing = 8, Children = { white } }, size: StyleSizes.Body, light: true);
    }

    // Each finished run's challenge, once: read back from Reports when it was kept, otherwise asked of the judge as the run is first seen finished,
    // once its questions are read so every chain starts at the turn that holds the answer.
    private async Task FindFinishedChallengesAsync(EvaluationCard card)
    {
        if (_graphStore is null || !_authorRuns.TryGetValue(card.Evaluation.Id, out var read))
            return;
        var waiting = read.Runs.Where(run => TrialStatuses.IsFinished(run.Run.Status) && !_challenges.ContainsKey(run.Run.RunId) && !_challengesLooked.Contains(run.Run.RunId)).ToArray();
        if (waiting.Length == 0 || (card.Evaluation.Benchmark is not null && !_authorBenchmarkQuestions.ContainsKey(BenchmarkKey(card.Evaluation))))
            return;

        IReadOnlyList<ReportRow> kept;
        try
        {
            kept = ReportsTable.ReadReports(KustoTable.Read(await _graphStore.QueryAsync(ReportsTable.ForEvaluationQuery(card.Evaluation.Id), CancellationToken.None).ConfigureAwait(true)));
        }
        catch (Exception exception)
        {
            _log.Warn($"Kept challenges could not be read: {DescribeReadFailure("Reports", exception, log: false)}");
            return;
        }

        foreach (var run in waiting)
        {
            _challengesLooked.Add(run.Run.RunId);
            if (kept.FirstOrDefault(row => row.Level == ChallengeAssessment.Level && row.RunId == run.Run.RunId && row.Parts > 0) is { } row)
            {
                try
                {
                    string? json = ReportsTable.Join(KustoTable.Read(await _graphStore.QueryAsync(ReportsTable.PartsQuery(row.ReportId), CancellationToken.None).ConfigureAwait(true)));
                    if (ChallengeAssessment.Read(json) is { } record)
                        _challenges[run.Run.RunId] = record;
                }
                catch (Exception exception)
                {
                    _log.Warn($"The kept challenge of {run.Run.RunId} could not be read: {DescribeReadFailure("Reports", exception, log: false)}");
                }
                continue;
            }
            var lowest = WorstOffenders.Of(run.Questions, AuthorPassesOf(card, run), leaveOut: AuthorLeftOut(card));
            if (lowest.Count > 0)
                await FindChallengeAsync(card, run, lowest);
        }
        DrawAuthorDetail(card);
    }

    // The judge's challenge kept in Reports under its own Level, apart from the reports the dissertation draws on.
    private async Task KeepChallengeAsync(EvaluationCard card, string runId, ChallengeRecord record)
    {
        if (_graphStore is null)
            return;
        try
        {
            await RecordReportAsync(ReportsTable.Records(BuildReport.NewReportId(), ChallengeAssessment.Level, card.Evaluation.Id, runId, BuildReport.FormVersion,
                DateTimeOffset.UtcNow, SignedInAuthor(), EvaluationsEveBuild(), ChallengeAssessment.Json(record)));
        }
        catch (Exception exception)
        {
            _log.Warn($"The challenge of {runId} could not be kept: {DescribeReadFailure("Reports", exception, log: false)}");
        }
    }

    // The trial of the memory and pass that answered a question worst, and its user's memory if it has been read.
    private (TrialRow? Trial, TrialMemory? Memory, string UserId) AuthorTrialMemoryOf(EvaluationCard card, AuthorRun run, QuestionResult result)
    {
        var memoryType = card.Evaluation.PlayedTrials.Where(played => EvaluationWords.MemoryShortName(played) == result.Memory).Cast<MemoryParameter?>().FirstOrDefault();
        var trial = memoryType is not { } answeredBy ? null : run.Run.Trials.FirstOrDefault(candidate =>
            candidate.MemoryType == EvaluationWords.MemoryType(answeredBy) && Math.Max(1, candidate.RunNumber) == result.LowestPass);
        if (trial is null || result.QuestionId.Length == 0)
            return (trial, null, string.Empty);
        string userId = LongMemEvalHistory.UserIdFor(trial.TrialId, result.QuestionId);
        return (trial, _authorMemory.TryGetValue(userId, out var memory) ? memory : null, userId);
    }

    private IReadOnlyList<ChainLink> AuthorChainOf(EvaluationCard card, AuthorRun run, QuestionResult result)
    {
        var (trial, memory, _) = AuthorTrialMemoryOf(card, run, result);
        var askedAt = trial is null ? null : TrialLines.QuestionAskedAt(run.StepsOf(trial.TrialId), result.Number);
        return EvidenceChain.Follow(result, _authorEvidenceTurns.GetValueOrDefault(result.QuestionId, []), memory, askedAt);
    }

    // The chain as one line a link, its mark first, so where the answer was lost reads at a glance. The chain as a dark blue box that expands and
    // collapses with its chevron at the right, its line saying where it first broke; each link a rounded box of its own, tinted by whether the
    // answer held there.
    private FrameworkElement AuthorChain(IReadOnlyList<ChainLink> links, string path)
    {
        var panel = new StackPanel { Spacing = 4 };
        foreach (var link in links)
            panel.Children.Add(AuthorRoundedLine(link.Mark, link.Stage, link.Detail,
                link.Held switch { true => AuthorHeldColor, false => AuthorFailedColor, null => AuthorDetailColor }, size: StyleSizes.Hint));
        var white = new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 6, 8, 6), Child = panel };
        string broke = links.FirstOrDefault(link => link.Held == false)?.Stage is { Length: > 0 } stage ? $"first broke at {stage}" : "held throughout";
        return AuthorTitledBox("Chain of Evidence", AuthorText(broke, StyleSizes.Hint, Colors.White, selectable: false), path, new StackPanel { Children = { white } }, size: StyleSizes.Hint);
    }

    // A labelled line on the dark blue, white letters, for what leads a box, as Problem leads the challenge.
    private static Border AuthorDarkLine(string label, string text, FrameworkElement? inside = null, FrameworkElement? corner = null)
    {
        // At 11 under Worst Response's 12, what it holds at 10.
        var block = new TextBlock { FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(Colors.White), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label + ": ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
        var panel = new StackPanel { Spacing = 6, Children = { block } };
        if (inside is not null)
        {
            // A light box on the dark one, its letters dark.
            if (inside is Border box)
                box.Background = new SolidColorBrush(Colors.White);
        }
        // What the box acts with sits at its bottom right, beside the last thing in it, inside its edge.
        FrameworkElement last = inside ?? new Border();
        if (corner is not null)
        {
            var foot = new Grid { ColumnSpacing = 8 };
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            corner.VerticalAlignment = VerticalAlignment.Bottom;
            corner.Margin = new Thickness(0, 0, -4, -2);
            foot.Children.Add(last);
            Grid.SetColumn(corner, 1);
            foot.Children.Add(corner);
            last = foot;
        }
        if (inside is not null || corner is not null)
            panel.Children.Add(last);
        return new Border { Background = new SolidColorBrush(AuthorSelectedColor), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 8), Child = panel };
    }

    // One line in a rounded box tinted by its ink, a mark first when it has one, then the label in bold: the challenge's reasons and its chain alike.
    // Its size a point under the box that holds it.
    private static Border AuthorRoundedLine(string? mark, string label, string text, Color ink, double size = 12)
    {
        var block = new TextBlock { FontSize = size, Foreground = new SolidColorBrush(AuthorHeadingColor), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (mark is not null)
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = mark + "  ", FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(ink) });
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label + ": ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x14, ink.R, ink.G, ink.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, ink.R, ink.G, ink.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5, 10, 5),
            Child = block
        };
    }

    // Asks the judge once for what the lowest answers share; the reply is kept for the window and written to Logs, so it outlives the page.
    private async Task FindChallengeAsync(EvaluationCard card, AuthorRun run, IReadOnlyList<QuestionResult> lowest)
    {
        string runId = run.Run.RunId;
        _challengeProblems.Remove(runId);
        string model = run.Run.Trials.Select(trial => trial.JudgeModel).FirstOrDefault(judge => judge.Length > 0) ?? card.Evaluation.JudgeModel ?? string.Empty;
        if (_generateClient is null || model.Length == 0)
        {
            _challengeProblems[runId] = _generateClient is null ? "the function app is not connected, so fnGenerate cannot be called." : "the run names no judge model.";
            _log.Warn($"The challenge of {runId} could not be asked: {_challengeProblems[runId]}");
            DrawAuthorDetail(card);
            return;
        }

        _challengesAsking.Add(runId);
        _log.Info($"Asking {model} for the challenge of {runId} over {lowest.Count} answers.");
        DrawAuthorDetail(card);
        try
        {
            // Every answer's memory is read first, so each chain is followed through the transcript and the graph rather than left unchecked.
            foreach (var result in lowest)
                if (AuthorTrialMemoryOf(card, run, result) is { Memory: null, UserId.Length: > 0 } unread)
                    await ReadAuthorMemoryAsync(card, unread.UserId);
            var chains = lowest.Select(result => AuthorChainOf(card, run, result)).ToArray();
            string prompt = ChallengeAssessment.BuildPrompt(lowest, chains);
            var reply = await _generateClient.GenerateAsync(
                prompt: prompt,
                interpretation: string.Empty,
                context: string.Empty,
                model: model,
                caller: ChallengeAssessment.Caller,
                maxTokens: ChallengeAssessment.MaxTokens,
                instruction: ChallengeAssessment.Instruction,
                channel: CostChannels.Automated,
                turnId: runId,
                thinking: ModelThinking.Off).ConfigureAwait(true);
            if (reply.Ok && reply.Response is { Length: > 0 } text)
            {
                var said = ChallengeAssessment.Parse(text);
                // Then the devil's advocate, on the one question Worst Response picked.
                string picked = ChallengeAssessment.Chain(text).Label;
                var verdicts = await AdvocateAsync(card, run, lowest.FirstOrDefault(result => result.Label == picked) ?? lowest[0], model).ConfigureAwait(true);
                var record = new ChallengeRecord(said.Headline, said.Fix, model, lowest.Select(result => result.Label).ToArray(), ChallengeAssessment.Instruction, prompt, text, verdicts);
                _challenges[runId] = record;
                _log.Info($"Challenge of {runId} from {model}: {said.Headline} | {said.Fix}");
                await KeepChallengeAsync(card, runId, record);
            }
            else
            {
                _challengeProblems[runId] = "the judge gave no reply: " + (reply.Failure?.ToString() ?? "fnGenerate returned nothing");
                _log.Warn($"The challenge of {runId} could not be asked: {_challengeProblems[runId]}");
            }
        }
        catch (Exception exception)
        {
            _challengeProblems[runId] = exception.Message;
            _log.Warn($"The challenge of {runId} could not be asked: {exception}");
        }
        finally
        {
            _challengesAsking.Remove(runId);
            DrawAuthorDetail(card);
        }
    }

    // One call on the picked question against every loaded session of its haystack; a check that fails is left out, not guessed.
    private async Task<IReadOnlyList<DevilsAdvocateVerdict>> AdvocateAsync(EvaluationCard card, AuthorRun run, QuestionResult result, string model)
    {
        if (_generateClient is null || !_authorBenchmarkQuestions.TryGetValue(BenchmarkKey(card.Evaluation), out var questions) || result.Number < 1 || result.Number > questions.Count)
            return [];
        var sessions = questions[result.Number - 1].Children
            .Where(session => !session.Detail.EndsWith(EvaluationStructure.AskedSession, StringComparison.Ordinal))
            .Select(session => (IReadOnlyList<string>)session.Children.SelectMany(conversation => conversation.Children).Select(turn => turn.Detail).ToArray())
            .ToArray();
        try
        {
            var reply = await _generateClient!.GenerateAsync(
                prompt: DevilsAdvocate.BuildPrompt(result.Prompt, result.ExpectedAnswer, sessions),
                interpretation: string.Empty,
                context: string.Empty,
                model: model,
                caller: DevilsAdvocate.Caller,
                maxTokens: DevilsAdvocate.MaxTokens,
                instruction: DevilsAdvocate.Instruction,
                channel: CostChannels.Automated,
                turnId: $"{run.Run.RunId}/{result.Label}",
                thinking: ModelThinking.Off).ConfigureAwait(true);
            if (reply.Ok && reply.Response is { Length: > 0 } text)
            {
                var verdict = DevilsAdvocate.Parse(result.Label, text);
                _log.Info($"Devil's advocate on {result.Label} in {run.Run.RunId}: {(verdict.Verdict.Length > 0 ? verdict.Verdict : "unclear")}");
                return [verdict];
            }
            _log.Warn($"The devil's advocate on {result.Label} in {run.Run.RunId} gave no reply: {reply.Failure?.ToString() ?? "fnGenerate returned nothing"}");
        }
        catch (Exception exception)
        {
            _log.Warn($"The devil's advocate on {result.Label} in {run.Run.RunId} failed: {exception.Message}");
        }
        return [];
    }

    // The devil's advocate inside Worst Response, a level under it like the Chain of Evidence: its verdict on the line, why and the turns inside.
    private Border AuthorDevilsAdvocate(DevilsAdvocateVerdict verdict, string path)
    {
        string word = verdict.Verdict.Length > 0 ? verdict.Verdict : "unclear";
        var line = AuthorRoundedLine(verdict.Verdict switch { DevilsAdvocate.Stated => "✓", DevilsAdvocate.Unsupported => "✗", _ => "?" },
            $"{BuildReport.QuestionHeading(verdict.Label)} {(verdict.Verdict == DevilsAdvocate.Stated ? "sound" : word)}", verdict.Because + (verdict.Turns.Length > 0 ? " Turns: " + verdict.Turns : string.Empty),
            verdict.Verdict switch { DevilsAdvocate.Stated => AuthorHeldColor, DevilsAdvocate.Unsupported => AuthorFailedColor, _ => Color.FromArgb(0xFF, 0xB4, 0x53, 0x09) }, size: StyleSizes.Hint);
        var white = new Border { Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 6, 8, 6), Child = line };
        return AuthorTitledBox("Devil's Advocate", AuthorText(DevilsAdvocate.Summary(verdict.Verdict), StyleSizes.Hint, Colors.White, selectable: false), path, new StackPanel { Children = { white } }, size: StyleSizes.Hint);
    }

    // A box with no badge given the height and the room below that a badged one has, so boxes side by side under a run match.
    private static Border AuthorUnbadged(Border box) => box.WithoutCornerBadge();

    private FrameworkElement AuthorMemoryBox(EvaluationCard card, AuthorRun? run, MemoryParameter memory, string path, StackPanel content)
    {
        bool open = _authorOpen.Contains(path);
        content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var chevron = new FontIcon { Glyph = AuthorChevron(open), FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center };
        var title = AuthorText(EvaluationWords.MemoryShortName(memory), StyleSizes.Body, Colors.White, selectable: false);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { chevron, title } };
        FrameworkElement right = new StackPanel();
        Controls.StatusBadge? badge = null;
        if (run is not null)
        {
            // Its cost and score over every pass, and its badge read from its trials as a run's is.
            var rows = run.Run.Trials.Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory)).ToArray();
            decimal answers = rows.Sum(trial => run.SpentOf(trial.TrialId).Answers);
            decimal judge = rows.Sum(trial => run.SpentOf(trial.TrialId).Judge);
            bool done = rows.Length > 0 && rows.All(trial => TrialStatuses.IsFinished(trial.Status)) && TrialStatuses.IsFinished(run.Run.Status);
            if (rows.Length > 0)
                badge = PassBadge(rows);
            right = AuthorScoreLine(AuthorScoresOnceDone(TrialScore.TrialLine(answers, judge, rows.SelectMany(trial => run.AnswersOf(trial.TrialId)).ToArray()), done),
                StyleSizes.Body, Colors.White, AuthorPassCaptionColor, captionsAsTooltips: true);
            right.VerticalAlignment = VerticalAlignment.Center;
        }
        // Without a badge yet, as while a run is queuing, the box keeps the gap a badge would.
        var memoryBox = AuthorExpandBox(left, chevron, right, path, content);
        return badge is null ? AuthorUnbadged(memoryBox) : memoryBox.WithCornerBadge(badge);
    }

    // What Eve was given, the packed prompt recall made, in one look wherever it is shown: the trial's steps and a question's Response.
    private static Border AuthorPackedPrompt(string packed, double size)
    {
        // Markdown, one packed part to a line, as Transcript draws it.
        var prompt = AuthorText(string.Empty, size, AuthorHeadingColor);
        MarkdownBoldText.SetText(prompt, RunReview.PackedMarkdown(packed));
        return new Border { Background = new SolidColorBrush(AuthorScoreCardColor), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 4), Child = prompt };
    }

    // One blue rounded box across the run: its line at the top, what it holds under it, expanding and collapsing only on the owner's
    // press. A pass and the run's Analysis are both drawn here, so they look and behave alike.
    private Border AuthorExpandBox(FrameworkElement left, FontIcon chevron, FrameworkElement right, string path, StackPanel content, bool light = false)
    {
        // The chevron leaves the line's left for its right end; Parent is not set while the panels are only built, so the left panel is searched.
        if (left is Panel holder && holder.Children.IndexOf(chevron) is int at and >= 0)
            holder.Children.RemoveAt(at);
        right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { right, chevron } };
        var button = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = AuthorRow(left, right)
        };
        KeepHoverReadable(button, light ? AuthorHoverColor : AuthorSelectedHoverColor, light ? AuthorHeadingColor : Colors.White);
        button.Click += (_, _) =>
        {
            bool opening = content.Visibility != Visibility.Visible;
            content.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = AuthorChevron(opening);
            if (opening)
                _authorOpen.Add(path);
            else
                _authorOpen.Remove(path);
        };

        return new Border
        {
            Background = new SolidColorBrush(light ? Colors.White : AuthorSelectedColor),
            BorderBrush = new SolidColorBrush(light ? AuthorBorderColor : AuthorSelectedColor),
            BorderThickness = new Thickness(light ? 1 : 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 6, 12, 8),
            Child = new StackPanel { Spacing = 8, Children = { button, content } }
        };
    }

    // The first blue box, above the challenge: its line the run's most relevant finding, pending until the answers are judged, and under it the
    // Analysis lines; drawn once the run is finished.
    private Border AuthorAnalysisBox(EvaluationCard card, AuthorRun? run, string path)
    {
        var content = new StackPanel { Spacing = 8 };
        bool open = _authorOpen.Contains(path);
        content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var chevron = new FontIcon { Glyph = AuthorChevron(open), FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center };
        var title = AuthorText("Comparison", StyleSizes.Body, Colors.White, selectable: false);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { chevron, title } };

        // Each memory's run score out of ten, the mean of its judged answers' points, beside its accuracy, so a tie in accuracy can still say which scored better.
        string? finding = run is null ? null : BenchmarkAccuracy.Finding(AuthorAccuracyByMemory(card, run), card.Evaluation.PlayedTrials
            .Select(memory => run.Run.Trials.Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory))
                .SelectMany(trial => run.AnswersOf(trial.TrialId))
                .Where(answer => answer.Composite is not null)
                .Select(answer => (double)answer.Composite!.Value)
                .DefaultIfEmpty(double.NaN)
                .Average())
            .Select(mean => double.IsNaN(mean) ? (double?)null : ResponseJudge.OutOfTen(mean))
            .ToArray());
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var line = AuthorText(finding ?? ResponseJudge.Unscored, StyleSizes.Body, finding is null ? AuthorPassCaptionColor : Colors.White, selectable: false);
        line.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        line.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(line);
        if (run?.Record is { NoteCostUsd: { } noteCost })
            right.Children.Add(AuthorScoreLine([new ScoreFigure(ScoreFigure.CostName, CostMoney.Rounded(noteCost), "what the note on why the passes differ cost")], StyleSizes.Body, Colors.White, AuthorPassCaptionColor, captionsAsTooltips: true));

        // The run's whole report, every question with every answer, the same form each time.
        var reported = run;
        var reportButtons = run is null ? null : AuthorReportButtons(() => TrialStatuses.IsFinished(reported!.Run.Status) ? RunReportOf(card, reported) : null, "the run's report");
        if (run is not null && AuthorRunSummary(card, run, path, reportButtons!) is { } summary)
            content.Children.Add(summary);
        else
        {
            // Under the box's title, past its 11-point chevron and the 10 between them, as what opens under a line starts under its words.
            var pending = AuthorText("Pending: each memory's accuracy, ranked among the published results, and why the passes differ, once the run's answers are judged.", StyleSizes.Body, Colors.White);
            pending.Margin = new Thickness(21, 0, 0, 0);
            content.Children.Add(pending);
        }

        return AuthorExpandBox(left, chevron, right, path, content);
    }

    // Each memory's accuracy over the run, each of its trials one pass.
    private static (string Name, PassAccuracy Accuracy)[] AuthorAccuracyByMemory(EvaluationCard card, AuthorRun run)
        => card.Evaluation.PlayedTrials
            .Select(memory => (Name: EvaluationWords.MemoryShortName(memory), Accuracy: BenchmarkAccuracy.OverPasses(run.Run.Trials
                .Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory))
                .Select(trial => run.AnswersOf(trial.TrialId)))))
            .ToArray();

    private static readonly Color AuthorRankEveColor = Color.FromArgb(0xFF, 0x0A, 0x6E, 0x8A);
    private static readonly Color AuthorRankStudyColor = Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8);
    private static readonly Color AuthorRankTrackColor = Color.FromArgb(0xFF, 0xDD, 0xE4, 0xEE);
    private static readonly Color AuthorRankBandColor = Color.FromArgb(0x99, 0x1F, 0x29, 0x37);
    private static readonly Color AuthorRankRuleColor = Color.FromArgb(0xFF, 0xE5, 0xE7, 0xEB);
    private const double AuthorRankBarWidth = 240;

    // The ranking as one table: each row's name with, under it, its model, the model's index, its setting and n, then a bar to one scale from 0 to
    // 100 and its accuracy; Eve's rows in her colour and bold.
    private static Grid AuthorRankingTable(IReadOnlyList<RankedResult> rows) => AuthorRankingTable([new ChartGroup(string.Empty, rows)]);

    // The same table in groups, eve's own unheaded and Aggregated headed on a run; a group with no name draws no heading.
    private static Grid AuthorRankingTable(IReadOnlyList<ChartGroup> groups)
    {
        // One line a row, the name and then its model, index, setting and n small after it.
        var table = new Grid { ColumnSpacing = 12, RowSpacing = 1 };
        // The names take what is left, up to 480, so a narrow window trims them rather than pushing what sits beside the table out of view.
        // Names and bars share what is left, the bar never wider than AuthorRankBarWidth, so a narrow window narrows the bar before it trims a name.
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120, MaxWidth = 480 });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = AuthorRankBarWidth });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });

        void Cell(int row, int column, FrameworkElement element)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            table.Children.Add(element);
        }

        int row = -1;
        foreach (var group in groups)
        {
            if (group.Name.Length > 0)
            {
                row++;
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var groupHeading = AuthorText(group.Name, StyleSizes.Body, AuthorDetailColor, selectable: false);
                groupHeading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                groupHeading.Margin = new Thickness(0, row == 0 ? 0 : 6, 0, 2);
                // Across the whole table, so a heading wider than the name column is never broken letter by letter.
                Grid.SetColumnSpan(groupHeading, 3);
                Cell(row, 0, groupHeading);
            }
            var rows = group.Rows;
            for (int index = 0; index < rows.Count; index++)
            {
                row++;
                var result = rows[index];
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var ink = result.IsEve ? AuthorRankEveColor : AuthorHeadingColor;

                // Eve's row sits in a rounded outline a size larger, so she stands out; every other row has the thinnest grey rule under it to track
                // across by.
                bool ruled = !result.IsEve && index < rows.Count - 1 && !rows[index + 1].IsEve;
                var behind = new Border
                {
                    CornerRadius = new CornerRadius(result.IsEve ? 6 : 0),
                    BorderBrush = new SolidColorBrush(result.IsEve ? AuthorRankEveColor : AuthorRankRuleColor),
                    BorderThickness = result.IsEve ? new Thickness(1.5) : ruled ? new Thickness(0, 0, 0, 0.5) : new Thickness(0),
                    Margin = new Thickness(-6, 0, -6, 0)
                };
                Grid.SetColumnSpan(behind, 3);
                Cell(row, 0, behind);
                double size = result.IsEve ? 13 : 12;

                var name = new TextBlock { FontSize = size, Margin = new Thickness(0, result.IsEve ? 3 : 1, 0, result.IsEve ? 3 : 1), Foreground = new SolidColorBrush(ink), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                Controls.EveName.AddTo(name.Inlines, result.Name, result.IsEve ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold);
                name.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "  " + AccuracyRanking.Detail(result), FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(AuthorDetailColor) });
                Cell(row, 0, name);

                double accuracy = (double)Math.Clamp(result.Accuracy, 0m, 100m);
                var track = new Grid { Height = 10, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(AuthorRankTrackColor), CornerRadius = new CornerRadius(3) };
                track.Children.Add(AuthorRankSpan(0, accuracy, new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(result.IsEve ? AuthorRankEveColor : AuthorRankStudyColor) }));
                // The ±2 SD band over the bar, the range inside which no difference is claimed.
                if (result.StandardDeviation is { } deviation && deviation > 0)
                {
                    double low = (double)Math.Clamp(result.Accuracy - 2 * deviation, 0m, 100m);
                    double high = (double)Math.Clamp(result.Accuracy + 2 * deviation, 0m, 100m);
                    track.Children.Add(AuthorRankSpan(low, high - low, new Border
                    {
                        Height = 4,
                        VerticalAlignment = VerticalAlignment.Center,
                        CornerRadius = new CornerRadius(2),
                        Background = new SolidColorBrush(AuthorRankBandColor)
                    }));
                }
                Cell(row, 1, track);

                var percent = AuthorText(result.IsGhost ? "—" : string.Create(CultureInfo.InvariantCulture, $"{result.Accuracy:0.#}%"), size, ink, selectable: false);
                percent.FontWeight = result.IsEve ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
                percent.HorizontalAlignment = HorizontalAlignment.Right;
                percent.VerticalAlignment = VerticalAlignment.Center;
                Cell(row, 2, percent);
                // A ghost row is not judged yet: faded, with its bar empty, as the unrun first run's box is.
                if (result.IsGhost)
                    foreach (var faded in new FrameworkElement[] { behind, name, track, percent })
                        faded.Opacity = 0.45;
            }
        }
        return table;
    }

    // A piece of a 0 to 100 track from start for width, laid by star columns so it scales with whatever width the track is given.
    private static Grid AuthorRankSpan(double start, double width, Border piece)
    {
        var span = new Grid();
        foreach (double share in new[] { start, width, Math.Max(0, 100 - start - width) })
            span.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        Grid.SetColumn(piece, 1);
        span.Children.Add(piece);
        return span;
    }

    // Re-Run plays a new run in parallel; its dropdown chooses Parallel or Serial outright, Serial playing one trial at a time so a later pass starts after an earlier
    // one has written its memory. An evaluation never run plays its first run, so the button reads Run until there is one to run again.
    private FrameworkElement AuthorNewRunButton(EvaluationCard card)
    {
        bool ran = _authorRuns.TryGetValue(card.Evaluation.Id, out var read) && read.Runs.Count > 0;
        string word = ran ? "Re-Run" : "Run";
        string name = $"{word}: a new run of every trial side by side; the arrow chooses Parallel or Serial";
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (string order in new[] { RunOrders.Parallel, RunOrders.Serial })
        {
            var item = new MenuFlyoutItem
            {
                Text = RunOrders.Word(order),
                Icon = new FontIcon { Glyph = "\uE768" }
            };
            ToolTipService.SetToolTip(item, order == RunOrders.Parallel ? "Every trial side by side" : "One trial at a time, each pass after the last has written its memory");
            item.Click += async (_, _) => await RunAuthorTrialsAsync(card, card.Evaluation.PlayedTrials, order);
            menu.Items.Add(item);
        }

        var newRun = StandardButtons.Create("\uE768", word, name);
        newRun.IsEnabled = _authorQueueing is null;
        newRun.Click += async (_, _) => await RunAuthorTrialsAsync(card, card.Evaluation.PlayedTrials, RunOrders.Parallel);
        return StandardButtons.WithChoices(newRun, $"Choose Parallel or Serial for a {word.ToLowerInvariant()}", menu);
    }

    // One pass's answers as a table, a row per question: the benchmark's yes or no, each criterion's points, their sum and the score.
    private static Grid AuthorWorkingTable(IReadOnlyList<WorkingRow> rows)
    {
        var table = new Grid { ColumnSpacing = 12, RowSpacing = 0 };
        string[] headings = ["Question", "Benchmark", .. ResponseJudge.Criteria.Select(name => char.ToUpperInvariant(name[0]) + name[1..]), "Points", "Score"];
        foreach (string _ in headings)
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock Cell(int row, int column, string text, bool heading = false)
        {
            var block = AuthorText(text, StyleSizes.Hint, heading ? AuthorDetailColor : AuthorHeadingColor, selectable: !heading);
            if (heading)
                block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            block.HorizontalAlignment = column >= 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Grid.SetRow(block, row);
            Grid.SetColumn(block, column);
            table.Children.Add(block);
            return block;
        }

        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int column = 0; column < headings.Length; column++)
            Cell(0, column, headings[column], heading: true);
        ToolTipService.SetToolTip(table.Children[1], "LongMemEval's own yes or no for the answer, asked in the same judge call and counted apart from the points");
        ToolTipService.SetToolTip(table.Children[headings.Length - 2], $"Each criterion 0 to {ResponseJudge.HighestScore}, summed out of {ResponseJudge.HighestCompositeScore}");
        ToolTipService.SetToolTip(table.Children[headings.Length - 1], $"The points × 10 / {ResponseJudge.HighestCompositeScore}");

        for (int index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            int at = index + 1;
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Cell(at, 0, row.Question.Length > 0 ? row.Question : (index + 1).ToString(CultureInfo.InvariantCulture));
            Cell(at, 1, row.Verdict);
            for (int criterion = 0; criterion < row.Criteria.Count; criterion++)
                Cell(at, 2 + criterion, row.Criteria[criterion]?.ToString(CultureInfo.InvariantCulture) ?? "—");
            Cell(at, 2 + row.Criteria.Count, row.Sum is { } sum ? $"{sum.ToString(CultureInfo.InvariantCulture)} / {ResponseJudge.HighestCompositeScore.ToString(CultureInfo.InvariantCulture)}" : "—");
            Cell(at, 3 + row.Criteria.Count, row.Score);
        }
        return table;
    }

    // The question that best shows the challenge, as its own line under the chain.
    private FrameworkElement AuthorEvidence(EvaluationCard card, AuthorRun run, IReadOnlyList<EvaluationBox> asked, QuestionResult evidence, string path)
    {
        // Under the chain, the evidence question drawn as Questions draws it, so it reads the same in both places.
        if (evidence.Number < 1 || evidence.Number > asked.Count)
            return new StackPanel();
        // Only the evidence's own memory.
        return QuestionView(new QuestionViewOptions(card, run, asked[evidence.Number - 1], evidence.Number, path) { Memory = evidence.Memory, Dark = true, TitleSize = 11 });
    }

    private static TextBlock AuthorSummaryNote(string text)
    {
        var block = AuthorText(text, StyleSizes.Hint, AuthorDetailColor);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static TextBlock AuthorSummaryText(string text)
    {
        var block = AuthorText(text, StyleSizes.Body, AuthorHeadingColor);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static readonly Color AuthorPassCaptionColor = Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF);

    // Every score line on the page, so the evaluation's, a run's, a pass's and a trial's read the same: "Cost: ~$0.016" with its caption small under
    // it, or with captionsAsTooltips as its tooltip, figures split by bars. The small line under a figure or a heading, the same size for both.
    private static double AuthorCaptionSize(double size) => Controls.ScoreLine.CaptionSize(size);

    private static FrameworkElement AuthorScoreLine(IReadOnlyList<ScoreFigure> figures, double size, Color valueColor, Color captionColor, bool captionsAsTooltips = false)
        => new Controls.ScoreLine(figures, size, valueColor, captionColor, captionsAsTooltips);

    // "Run 5 · Serial · Started: 11-08 16:25 CST": each figure says what it is; a run from before the choice played side by side. How long it took
    // is in its badge.
    private static string AuthorRunHeading(AuthorRun run, int number)
        => $"Run {number.ToString(CultureInfo.InvariantCulture)} · {RunOrders.Word(run.Run.Trials.Select(trial => trial.RunOrder).FirstOrDefault(order => order.Length > 0))} · Started: {DisplayClock.Format(run.Run.StartedAt, "MM-dd HH:mm")}";

    // "Answers: Sonnet 5.5 · Judge: Haiku 5.5", so a judge apart from the answering model is plain; nothing for a run whose trials name no model.
    private static string AuthorRunModels(IEnumerable<TrialRow> trials)
    {
        string answers = trials.Select(trial => trial.Model).FirstOrDefault(model => model.Length > 0) ?? string.Empty;
        string judge = trials.Select(trial => trial.JudgeModel).FirstOrDefault(model => model.Length > 0) ?? string.Empty;
        static string Short(string model) => AccuracyRanking.ModelName(model).Replace("Claude ", string.Empty, StringComparison.Ordinal);
        var parts = new List<string>();
        if (answers.Length > 0)
            parts.Add("Answers: " + Short(answers));
        if (judge.Length > 0)
            parts.Add("Judge: " + Short(judge));
        return string.Join(" · ", parts);
    }

    // "Cost: ~$0.007  |  Ephemeral: 4.2  |  Persistent: 3.3": all the run cost, then each memory's score in this run, never a mean across memories.
    // A score reads pending until everything under it is done, so no partial average reads as a result; a cost is what was spent and always shows.
    private static IReadOnlyList<ScoreFigure> AuthorScoresOnceDone(IReadOnlyList<ScoreFigure> figures, bool done)
        => done ? figures : figures.Select(figure => figure.Name == AuthorCostFigure ? figure : figure with { Value = ResponseJudge.Unscored, Caption = string.Empty }).ToArray();

    // The name TrialScore gives its cost figure, read here only so a pending score line keeps its cost.
    private const string AuthorCostFigure = "Cost";

    private static IReadOnlyList<ScoreFigure> AuthorRunScores(EvaluationCard card, AuthorRun run)
    {
        // An unfinished run shows every memory it will play, since a memory's trial row appears only when its turn comes; a finished run shows what it played.
        bool unfinished = !TrialStatuses.IsFinished(run.Run.Status);
        var (answers, judge) = run.SpentAll;
        return TrialScore.Line(answers, judge, card.Evaluation.PlayedTrials
            .Where(memory => unfinished || run.Run.Trials.Any(trial => trial.MemoryType == EvaluationWords.MemoryType(memory)))
            .Select(memory =>
                (EvaluationWords.MemoryShortName(memory),
                 (IReadOnlyCollection<RunAnswer>)run.Run.Trials.Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory)).SelectMany(trial => run.AnswersOf(trial.TrialId)).ToArray())));
    }

    // A judge's verdict on an answer, green or red, with what that judge asks on hover.
    private static TextBlock AuthorVerdictText(string text, bool passed, string tooltip)
    {
        var verdict = new TextBlock { Text = text, FontSize = StyleSizes.Body, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(passed ? AuthorHeldColor : AuthorFailedColor), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(verdict, tooltip);
        return verdict;
    }

    // "Cost: ~$0.004", in one size and weight wherever a cost is shown, so the costs line up down the page.
    private static TextBlock AuthorCostText(decimal cost)
    {
        var text = AuthorText("Cost: " + CostMoney.Rounded(cost), StyleSizes.Body, AuthorHeadingColor, selectable: false);
        text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        text.VerticalAlignment = VerticalAlignment.Center;
        return text;
    }

    // What a line says on the left, and what it reports on the right edge.
    private static Grid AuthorRow(FrameworkElement left, FrameworkElement right)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(left);
        Grid.SetColumn(right, 1);
        row.Children.Add(right);
        return row;
    }

    private static readonly Color AuthorScoreCardColor = Color.FromArgb(0xFF, 0xEE, 0xF3, 0xF9);

    // The answer's score in a box of its own: the score and the benchmark's verdict large, then one row per criterion, its plain name, its score of 3 and the judge's reason.
    private static Border AuthorScoreCard(RunAnswer answer)
    {
        var card = new StackPanel { Spacing = 3 };
        var score = AuthorText(answer.Composite is { } composite ? "Score: " + ResponseJudge.ScoreText(composite) : answer.Judgment, StyleSizes.SectionHeading, AuthorHeadingColor, selectable: false);
        score.FontWeight = Microsoft.UI.Text.FontWeights.Bold;

        // The benchmark's own judge and Eve's Partial Credit, or her strict judge on an older answer, sit at the right, beside the cost.
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        if (answer.BenchmarkPassed is { } passed)
            right.Children.Add(AuthorVerdictText($"{answer.BenchmarkJudge}'s judge: " + (passed ? "passed" : "failed"), passed,
                $"{answer.BenchmarkJudge}'s own published check, asked of the judge. Its yes or no is what the benchmark's published accuracy counts; the score is MaaS's own rubric."));
        if (answer.Partial is { } partial)
            right.Children.Add(AuthorVerdictText(partial.Line, partial.Credit >= 1,
                "MaaS's own check: the share of the expected answer's parts the response gave, what it left out, and anything it gave that is not part of the answer."));
        else if (answer.StrictPassed is { } strict)
            right.Children.Add(AuthorVerdictText("MaaS's strict judge: " + (strict ? "passed" : "failed"), strict,
                "MaaS's own check: every part of the expected answer given, and nothing false claimed about the user. A partial answer fails it however generous the benchmark's judge is."));
        if (answer.JudgeCostUsd is { } cost)
            right.Children.Add(AuthorCostText(cost));
        card.Children.Add(AuthorRow(score, right));

        if (answer.Criteria.Count == 0)
        {
            card.Children.Add(AuthorText(answer.JudgmentDetail, StyleSizes.Body, AuthorDetailColor));
        }
        else
        {
            var table = AuthorCriteriaTable(answer.Criteria);
            card.Children.Add(table);
        }

        return new Border
        {
            Background = new SolidColorBrush(AuthorScoreCardColor),
            BorderBrush = new SolidColorBrush(AuthorCardColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5, 10, 6),
            Margin = new Thickness(0, 4, 0, 0),
            Child = card
        };
    }

    // Each criterion's plain name, its points and the judge's reason, one row each; the score card and the Responses page's Score box both draw it.
    // A closing row, when given, sits under the criteria in the same columns, as Run's average does.
    private static Grid AuthorCriteriaTable(IReadOnlyList<CriterionScore> criteria, (string Name, string Points, FrameworkElement Note)? closing = null)
    {
        var table = new Grid { ColumnSpacing = 12, RowSpacing = 1 };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int index = 0; index < criteria.Count; index++)
        {
            var criterion = criteria[index];
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = AuthorText(ResponseJudge.ShownName(criterion.Criterion), StyleSizes.Body, AuthorHeadingColor, selectable: false);
            name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var points = AuthorText(ResponseJudge.CriterionText(criterion.Score), StyleSizes.Body,
                criterion.Score == 0 ? AuthorFailedColor : AuthorHeadingColor, selectable: false);
            var reason = AuthorText(criterion.Reason, StyleSizes.Body, AuthorHeadingColor);
            reason.TextWrapping = TextWrapping.Wrap;
            foreach (var (cell, column) in new (FrameworkElement, int)[] { (name, 0), (points, 1), (reason, 2) })
            {
                Grid.SetRow(cell, index);
                Grid.SetColumn(cell, column);
                table.Children.Add(cell);
            }
        }
        if (closing is { } last)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = AuthorText(last.Name, StyleSizes.Body, AuthorHeadingColor, selectable: false);
            name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var points = AuthorText(last.Points, StyleSizes.Body, AuthorHeadingColor, selectable: false);
            foreach (var (cell, column) in new (FrameworkElement, int)[] { (name, 0), (points, 1), (last.Note, 2) })
            {
                cell.Margin = new Thickness(0, 3, 0, 0);
                Grid.SetRow(cell, criteria.Count);
                Grid.SetColumn(cell, column);
                table.Children.Add(cell);
            }
        }
        return table;
    }

    private IReadOnlyDictionary<string, DateTimeOffset> _evaluationCreatedAt = new Dictionary<string, DateTimeOffset>();

    // The evaluation's whole spend, then each memory's mean over every scored answer in every run: "Cost: ~$0.063  |  Ephemeral: 4.2  |  Persistent: 5.4".
    // Null before any run.
    private IReadOnlyList<ScoreFigure>? AuthorCardScores(EvaluationCard card)
    {
        if (!_authorRuns.TryGetValue(card.Evaluation.Id, out var read) || read.Runs.Count == 0)
            return null;

        return TrialScore.Line(read.Runs.Sum(run => run.SpentAll.Answers), read.Runs.Sum(run => run.SpentAll.Judge), card.Evaluation.PlayedTrials.Select(memory =>
            (EvaluationWords.MemoryShortName(memory),
             (IReadOnlyCollection<RunAnswer>)read.Runs.SelectMany(run => run.Run.Trials.Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory)).SelectMany(trial => run.AnswersOf(trial.TrialId))).ToArray())));
    }

    // "Created 11-07 09:20 CST · 3 runs", then the version once an edit has made a second; the spend is on the right with the scores.
    private string AuthorCardLine(EvaluationCard card)
    {
        var evaluation = card.Evaluation;
        var parts = new List<string>();
        if (_evaluationCreatedAt.TryGetValue(evaluation.Id, out var created))
            parts.Add("Created " + DisplayClock.Format(created, "MM-dd HH:mm"));
        if (_authorRuns.TryGetValue(evaluation.Id, out var read) && read.Runs.Count > 0)
        {
            parts.Add($"{read.Runs.Count.ToString(CultureInfo.InvariantCulture)} run{(read.Runs.Count == 1 ? string.Empty : "s")}");
        }
        if (evaluation.Version > 1)
            parts.Add($"version {evaluation.Version}, edited {DisplayClock.Format(evaluation.SavedAt, "MM-dd HH:mm")}");
        return string.Join(" · ", parts);
    }

    // The evaluation's name and when it was made on the left, its score line alone on the right; under them a button line, Delete and Edit at its far
    // left, the badge and Run at its far right.
    private Grid AuthorHeader(EvaluationCard card)
    {
        var header = new Grid { ColumnSpacing = 16, RowSpacing = 8 };
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = AuthorText("Evaluation: " + card.DisplayName, StyleSizes.PageTitle, Colors.White);
        name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        // When it was made, how many runs and its version are the name's tooltip, so the header holds only the name, the scores and the buttons.
        ToolTipService.SetToolTip(name, AuthorCardLine(card));
        var title = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(name);
        header.Children.Add(title);

        var right = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        // The same size as the evaluation's name, so the header reads as one line.
        if (AuthorCardScores(card) is { } scores)
        {
            var scoreLine = AuthorScoreLine(AuthorScoresOnceDone(scores, !card.Summary.AnyUnfinished), StyleSizes.PageTitle, Colors.White, AuthorCardDetailColor, captionsAsTooltips: true);
            scoreLine.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(scoreLine);
        }

        // Every button together at the right, Re-Run first.
        var changes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var button in AuthorEvaluationButtons(card))
            changes.Children.Add(button);
        var buttons = changes;
        Grid.SetRow(buttons, 1);
        Grid.SetColumnSpan(buttons, 2);
        header.Children.Add(buttons);

        Grid.SetColumn(right, 1);
        header.Children.Add(right);
        return header;
    }

    // Each trial's state as Deploy shows a row's: the shared badge with the Trials page's word, spinning while it is in flight.
    // Only the run being queued says QUEUING; every other badge comes from a status.
    private static Controls.StatusBadge StatusBadgeFor(string? status, bool queuing = false)
        => queuing ? BadgeFor(Controls.BadgeState.Running, "QUEUING") : BadgeFor(Controls.TrialBadges.State(status));

    private static Controls.StatusBadge BadgeFor(Controls.BadgeState state, string? word = null)
        => new() { State = state, Text = word ?? Controls.TrialBadges.Word(state), IsBusy = Controls.BadgeRollup.IsBusy(state), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };

    // A run's badge, read from its trials by the rule Deploy's collapsed rows follow, and how long it has played, "SUCCEEDED: 8:23"; Elapsed counts
    // from the run's first step, so a wait in the queue is not play. The evaluation shows its newest run's.
    private static Controls.StatusBadge RunBadge(EvaluationCard card, AuthorRun run)
    {
        int notYetStarted = card.Evaluation.PlayedTrials.Count(memory => run.Run.Trials.All(trial => trial.MemoryType != EvaluationWords.MemoryType(memory)));
        var statuses = run.Run.Trials.Select(trial => trial.Status).ToArray();
        var elapsed = RunTable.PlayingElapsed(run.Run, run.Steps?.Values.SelectMany(rows => rows), DateTimeOffset.UtcNow);
        string word = Controls.TrialBadges.RunText(run.Run.Status, statuses, notYetStarted);
        return BadgeFor(Controls.TrialBadges.Run(run.Run.Status, statuses, notYetStarted), RunTable.TimedBadgeText(word, elapsed));
    }

    // A pass's badge, read from its own trials as a run's is from all of them.
    private static Controls.StatusBadge PassBadge(IReadOnlyCollection<TrialRow> trials)
    {
        var states = trials.Select(trial => Controls.TrialBadges.State(trial.Status)).ToArray();
        return BadgeFor(Controls.BadgeRollup.Parent(states), Controls.TrialBadges.ParentText(states));
    }

    // A small button with its icon and its word, as every Copy is: one press, one piece, no menu.
    private static Button AuthorWordButton(string glyph, string word, string name) => StandardButtons.Small(glyph, word, name);

    // What can be done to one evaluation, the same buttons wherever it is drawn: Re-Run, Delete, Edit and Report. Evaluation's bar draws its own
    // Re-Run, Cancel and Delete in that order, so it asks for Edit and Report alone.
    private List<FrameworkElement> AuthorEvaluationButtons(EvaluationCard card, bool withDelete = true)
    {
        var delete = StandardButtons.Create("\uE74D", "Delete", "Delete this evaluation with its runs, trials, scores, reports and its trial users' memories; asks first");
        delete.Click += async (_, _) => await DeleteAuthorEvaluationAsync(card);
        var edit = StandardButtons.Create("\uE70F", "Edit", "Edit this evaluation");
        edit.Click += (_, _) => EditAuthorEvaluation(card);
        // One Report: pressed, it copies the report, and its arrow exports it.
        var report = StandardButtons.Create("\uE8C8", "Report", "Copy the evaluation's report: its finished runs taken together, as Markdown");
        report.Click += (sender, _) =>
        {
            if (EvaluationReportOf(card) is { } written)
                CopyTextToClipboard(ReportMarkdown.Write(written), "the evaluation's report", sender);
            else
                ConfirmCopy(sender, "Nothing finished yet");
        };
        var exports = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        var export = new MenuFlyoutItem { Text = "Export…", Icon = new FontIcon { Glyph = "\uE74E" } };
        ToolTipService.SetToolTip(export, "Write the evaluation's report to a folder you choose, as Markdown and JSON");
        export.Click += async (_, _) =>
        {
            if (EvaluationReportOf(card) is { } written)
                await SaveReportAsync(written, "the evaluation's report");
        };
        exports.Items.Add(export);
        var reportPair = StandardButtons.WithChoices(report, "Export the report instead", exports);
        // The main action first.
        return withDelete ? [AuthorNewRunButton(card), delete, edit, reportPair] : [edit, reportPair];
    }

    private async void EditAuthorEvaluation(EvaluationCard card)
    {
        await ReadQuestionSetVersionsForEditorAsync().ConfigureAwait(true);
        await ReadLoadedSetsForEditorAsync().ConfigureAwait(true);
        ShowEvaluation(card.Evaluation, stored: card.Evaluation);
        OpenEvaluationEditor("Edit " + card.DisplayName);
    }

    // Each checked trial's badge reads QUEUING and spins from the press until the run is queued; after that the poll keeps the badges current.
    private async Task RunAuthorTrialsAsync(EvaluationCard card, IReadOnlyList<MemoryParameter> trials, string runOrder)
    {
        PrepareEvaluationsControls();
        // How many runs there were before this one, so the run that replaces the stand-in is known when it is read.
        _authorRunsBeforeStandIn[card.Evaluation.Id] = _authorRuns.TryGetValue(card.Evaluation.Id, out var before) ? before.Runs.Count : 0;
        _authorQueueing = (card.Evaluation.Id, trials, runOrder);
        DrawAuthorDetail(card);
        try
        {
            await QueueAndStartTrialAsync(card.Evaluation, previous: null, trials, runOrder);
        }
        finally
        {
            _authorQueueing = null;
            _authorRuns.Remove(card.Evaluation.Id);
            DrawAuthorDetail(card);
        }
    }

    private static string BenchmarkKey(Evaluation evaluation) => $"{evaluation.Id} v{evaluation.Version}";

    // Reads the named questions and every turn of their sessions, then redraws the page.
    private async Task ReadAuthorBenchmarkQuestionsAsync(EvaluationCard card)
    {
        if (_graphStore is null || card.Evaluation.Benchmark is not { } benchmark)
            return;

        IReadOnlyList<EvaluationBox> boxes;
        string key = BenchmarkKey(card.Evaluation);
        string notLoaded = $"{card.DisplayName}'s questions are not loaded: import {benchmark.Name} {benchmark.Flavor} on Data, Benchmarks.";
        try
        {
            if (!await _graphStore.TableExistsAsync(EveTables.Questions, CancellationToken.None).ConfigureAwait(true))
            {
                _authorBenchmarkProblems[key] = notLoaded;
                DrawAuthorDetail(card);
                return;
            }
            var questions = LongMemEvalPublication.ReadQuestions(KustoTable.Read(
                await _graphStore.QueryAsync(LongMemEvalPublication.QuestionsByIdQuery(benchmark.Flavor, benchmark.QuestionIds), CancellationToken.None).ConfigureAwait(true)));
            var keys = questions.SelectMany(question => question.SessionKeys).Distinct(StringComparer.Ordinal).ToArray();
            var turns = keys.Length == 0
                ? new Dictionary<string, IReadOnlyList<LongMemEvalTurn>>()
                : LongMemEvalPublication.ReadTurns(KustoTable.Read(await _graphStore.QueryAsync(LongMemEvalPublication.TurnsQuery(keys), CancellationToken.None).ConfigureAwait(true)));
            boxes = EvaluationStructure.BenchmarkQuestions(benchmark.QuestionIds, questions, turns);
            foreach (var question in questions)
                _authorEvidenceTurns[question.QuestionId] = question.SessionKeys
                    .SelectMany((key, session) => (turns.TryGetValue(key, out var held) ? held : [])
                        .Select((turn, index) => (Turn: turn, Index: index))
                        .Where(pair => pair.Turn.HasAnswer)
                        .Select(pair => new EvidenceTurn(session + 1, pair.Index + 1, pair.Turn.Role, pair.Turn.Content)))
                    .ToArray();
        }
        catch (Exception exception)
        {
            _authorBenchmarkProblems[key] = $"The questions of {card.DisplayName} could not be read: {DescribeReadFailure("Evaluation", exception)}";
            SetFooterPageLine(AppTab.Evaluations, _authorBenchmarkProblems[key]);
            DrawAuthorDetail(card);
            return;
        }

        if (boxes.Count == 0)
            _authorBenchmarkProblems[key] = notLoaded;
        else
            _authorBenchmarkProblems.Remove(key);
        _authorBenchmarkQuestions[key] = boxes;
        DrawAuthorDetail(card);
    }

    // Deleting appends a version marked deleted, then deletes the runs of every deleted evaluation.
    // eve-documentation/DECISIONS.md#decision-deleting-an-evaluation-deletes-its-runs
    private async Task DeleteAuthorEvaluationAsync(EvaluationCard card)
    {
        if (!await ConfirmAuthorAsync($"Delete {card.DisplayName}?",
                "Its runs, trials, scores and reports, and the memories its trial users built, are deleted with it, for good.", "Delete"))
            return;

        await AppendAuthorChangeAsync(card, card.Evaluation with { DeletedAt = DateTimeOffset.UtcNow }, $"Deleted {card.DisplayName}; deleting its runs…");
        await DeleteRunsOfDeletedEvaluationsAsync().ConfigureAwait(true);
    }

    // Every deleted evaluation's runs, trials, steps, judgments and reports, then each trial's users' transcripts, graph and logs through the shared
    // purge functions, as the Governance page empties them.
    private async Task DeleteRunsOfDeletedEvaluationsAsync()
        => await PurgeUnkeptRunsAsync(line => SetFooterPageLine(AppTab.Evaluations, line), maas.Purge.PurgeRecordedData.UserGroups).ConfigureAwait(true);

    // Every trial user no kept evaluation holds, purged of the chosen kinds through the shared purge functions; then the deleted evaluations'
    // steps, judgments, trials, runs and reports. Returns the sentence that says what happened.
    private async Task<string> PurgeUnkeptRunsAsync(Action<string> show, IReadOnlyCollection<maas.Purge.PurgeGroup> groups)
    {
        if (_graphStore is null)
            return "Data Explorer is not connected; sign in first.";
        var failures = new List<string>();
        int purgedTrials = 0;
        try
        {
            show("Reading which trial users no kept evaluation holds…");
            var users = maas.Purge.PurgeUser.Read(KustoTable.Read(await _graphStore.QueryAsync(maas.Purge.PurgeRecordedData.UsersQuery, CancellationToken.None).ConfigureAwait(true)));
            var kept = KustoTable.Read(await _graphStore.QueryAsync(EvaluationDeletion.KeptTrialIdsQuery, CancellationToken.None).ConfigureAwait(true))
                .Select(row => row.Text("TrialId") ?? string.Empty);
            var unkept = EvaluationDeletion.UnkeptTrialIds(users.Where(user => maas.Purge.TrialUserNames.IsTrialUser(user.UserId))
                .Select(user => maas.Purge.TrialUserNames.TrialIdOf(user.UserId)), kept);

            if (unkept.Count > 0)
            {
                if (_generateClient is null || CreateFunctionAppTokenProvider() is not { } tokenProvider)
                    failures.Add("no trial user was purged: the function app is not configured, so the shared purge functions cannot be called");
                else
                {
                    var client = maas.Providers.SharedPurgeClient.Beside(_generateClient.InvokeUri, tokenProvider);
                    var functions = groups.Where(group => group.ByUser).Select(maas.Providers.SharedPurgeClient.FunctionFor).ToArray();
                    for (int index = 0; index < unkept.Count; index++)
                    {
                        show($"Purging trial users no kept evaluation holds: trial {index + 1} of {unkept.Count}…");
                        foreach (string function in functions)
                            failures.AddRange((await client.PurgeAsync(function, maas.Purge.PurgeWhose.UsersStartingWith(unkept[index]), CancellationToken.None).ConfigureAwait(true)).Failures);
                        purgedTrials++;
                    }
                }
            }

            var evaluationIds = KustoTable.Read(await _graphStore.QueryAsync(EvaluationDeletion.DeletedIdsQuery, CancellationToken.None).ConfigureAwait(true))
                .Select(row => row.Text("Id") ?? string.Empty).Where(id => id.Length > 0).ToArray();
            if (evaluationIds.Length > 0)
            {
                var trialIds = KustoTable.Read(await _graphStore.QueryAsync(EvaluationDeletion.TrialIdsQuery(evaluationIds), CancellationToken.None).ConfigureAwait(true))
                    .Select(row => row.Text("TrialId") ?? string.Empty).Where(id => id.Length > 0).ToArray();
                foreach (var (description, command) in EvaluationDeletion.Commands(evaluationIds, trialIds))
                {
                    show($"Deleted evaluations: {description}…");
                    await _graphStore.ExecuteCommandAsync(command, CancellationToken.None).ConfigureAwait(true);
                }
            }
        }
        catch (Exception exception)
        {
            failures.Add(DescribeReadFailure("Evaluation", exception));
        }

        string said = failures.Count == 0
            ? $"Purged the users of {LogDetail.Plural(purgedTrials, "trial")} no kept evaluation holds, and every deleted evaluation's runs, scores and reports."
            : $"Purged, but not everything: {string.Join("; ", failures)}";
        show(said);
        if (failures.Count > 0)
            _log.Error("Purging unkept runs: " + string.Join("; ", failures));
        else
            _log.Info(said);
        return said;
    }

    private async Task AppendAuthorChangeAsync(EvaluationCard card, Evaluation changed, string done)
    {
        if (_graphStore is null)
        {
            SetFooterPageLine(AppTab.Evaluations, "Data Explorer is not configured, so nothing can be appended.");
            return;
        }

        try
        {
            await AppendEvaluationVersionAsync(changed).ConfigureAwait(true);
            _log.Info($"{done} Version {_lastSavedVersion} of {card.Evaluation.Id}.");
            SetFooterPageLine(AppTab.Evaluations, done);
        }
        catch (Exception exception)
        {
            SetFooterPageLine(AppTab.Evaluations, $"{card.DisplayName} was not changed: {DescribeReadFailure("Evaluation", exception)}");
        }
    }

    // A plain question with the action named on its button, and Cancel the default.
    private async Task<bool> ConfirmAuthorAsync(string title, string detail, string action)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = (Content as FrameworkElement)?.XamlRoot
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    // One line, "Trial 1: …" or "User: …", cut at the box's edge; a press shows it whole and expands what it holds, a second collapses both.
    // twoLines puts the heading alone above a smaller detail, and a size sets the text, as a history's turns are set small.
    // openInOwnColour opens a dark line onto its own blue rather than white, for what holds white boxes of its own; pressed runs after each press.
    private FrameworkElement AuthorLine(string heading, string detail, string? path = null, bool dark = false, Func<UIElement>? inside = null, UIElement? trailing = null, bool twoLines = false, double? size = null, Controls.StatusBadge? badge = null, double titleSize = 14, bool openInOwnColour = false, Action? pressed = null)
    {
        var text = new TextBlock
        {
            // A second line a point under its heading, at least 10.
            FontSize = size ?? (twoLines ? Math.Max(10, titleSize - 2) : 13),
            Foreground = new SolidColorBrush(dark ? Colors.White : AuthorHeadingColor),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        };
        if (!twoLines)
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = detail.Length > 0 ? heading + ": " : heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = detail, Foreground = new SolidColorBrush(dark ? AuthorDarkDetailColor : AuthorDetailColor) });
        FrameworkElement label = text;
        if (twoLines)
        {
            var title = new TextBlock { Text = heading, FontSize = titleSize, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(dark ? Colors.White : AuthorHeadingColor) };
            label = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { title, text } };
        }

        // A line that opens shows a caret at its left, so it is plain that it opens.
        var caret = new FontIcon { Glyph = AuthorChevron(false), FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(dark ? Colors.White : AuthorDetailColor), VerticalAlignment = VerticalAlignment.Center };


        // A line that holds something is one rounded box: the line across its top, and what it holds opening inside the same box below it.
        bool holds = inside is not null;
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(dark ? AuthorSelectedColor : Colors.White),
            BorderBrush = new SolidColorBrush(dark ? AuthorSelectedColor : AuthorBorderColor),
            BorderThickness = new Thickness(holds ? 0 : 1),
            CornerRadius = new CornerRadius(holds ? 5 : 6),
            // A two-line box, a pass or a question, sits tighter.
            Padding = size is not null ? new Thickness(8, 2, 8, 2) : twoLines ? new Thickness(10, 4, 10, 3) : new Thickness(10, 6, 10, 6),
            Content = label
        };

        // What the line reports about itself, such as a trial's badge and times, sits at its right end, inside the box.
        if (trailing is not null)
        {
            var content = new Grid { ColumnSpacing = 12 };
            // The heading keeps half the line however many buttons trail it, so a long row of them can never squeeze the question out of sight.
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (trailing is FrameworkElement trailingElement)
                trailingElement.HorizontalAlignment = HorizontalAlignment.Right;
            label.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(label);
            Grid.SetColumn((FrameworkElement)trailing, 1);
            content.Children.Add(trailing);
            button.Content = content;
        }

        // Every line ends in its caret, after everything it reports, so it is plain that it expands.
        {
            var withCaret = new Grid { ColumnSpacing = 10 };
            withCaret.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            withCaret.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            withCaret.Children.Add((UIElement)button.Content);
            Grid.SetColumn(caret, 1);
            withCaret.Children.Add(caret);
            button.Content = withCaret;
        }

        ToolTipService.SetToolTip(button, holds ? "Press to expand; press again to collapse" : "Press to expand it whole; press again to collapse it to one line");
        KeepHoverReadable(button, dark ? AuthorSelectedHoverColor : AuthorHoverColor, dark ? Colors.White : AuthorHeadingColor);

        // What opens starts under the line's words, past its 10 of padding.
        var opened = new Border { Background = new SolidColorBrush(openInOwnColour && dark ? AuthorSelectedColor : Colors.White), CornerRadius = new CornerRadius(0, 0, 5, 5), Padding = new Thickness(holds ? 11 : 12, 4, 12, 8), Visibility = Visibility.Collapsed };
        FrameworkElement result = button;
        if (holds)
        {
            // The box behind the line is the line's own colour, so a dark line shows no white edge under it; what it opens to is white.
            result = new Border
            {
                Background = new SolidColorBrush(dark ? AuthorSelectedColor : Colors.White),
                BorderBrush = new SolidColorBrush(dark ? AuthorSelectedColor : AuthorBorderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = new StackPanel { Children = { button, opened } }
            };
        }

        void Show(bool open)
        {
            text.MaxLines = open ? 0 : 1;
            text.TextWrapping = open ? TextWrapping.Wrap : TextWrapping.NoWrap;
            // Once a line that holds nothing is open, its words can be selected and copied; pressed shut it takes presses again.
            if (!holds)
                text.IsTextSelectionEnabled = open;
            caret.Glyph = AuthorChevron(open);
            if (holds)
            {
                if (open && opened.Child is null)
                    opened.Child = inside!();
                opened.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                button.CornerRadius = open ? new CornerRadius(5, 5, 0, 0) : new CornerRadius(5);
            }

            if (path is not null)
            {
                if (open)
                    _authorOpen.Add(path);
                else
                    _authorOpen.Remove(path);
            }
        }

        if (path is not null && _authorOpen.Contains(path))
            Show(true);
        button.Click += (_, _) =>
        {
            Show(text.MaxLines == 1);
            pressed?.Invoke();
        };
        return result.WithCornerBadge(badge);
    }

    // The app runs dark, so a button drawn in code took the dark theme's pale hover and its text vanished under the pointer; these hold it to the box's own colors.
    private static void KeepHoverReadable(Button button, Color hover, Color foreground)
    {
        foreach (string state in new[] { "PointerOver", "Pressed" })
        {
            button.Resources["ButtonBackground" + state] = new SolidColorBrush(hover);
            button.Resources["ButtonBorderBrush" + state] = new SolidColorBrush(AuthorBorderColor);
            button.Resources["ButtonForeground" + state] = new SolidColorBrush(foreground);
        }
    }

    // Every run of the evaluation, newest first, with each run's answers and spend; the steps of all of them in one read.
    // Every page that draws a card's runs asks here, so a run started from any of them is followed until it finishes.
    private void ReadAuthorRunsWhenDue(EvaluationCard card)
    {
        bool known = _authorRuns.TryGetValue(card.Evaluation.Id, out var read);
        if (RunReview.ReadAgain(known, card.Summary.AnyUnfinished, known ? read.Runs.Select(run => run.Run.Status) : Enumerable.Empty<string>(), known ? DateTimeOffset.UtcNow - read.ReadAt : TimeSpan.Zero))
            _ = ReadAuthorRunsAsync(card);
    }

    private async Task ReadAuthorRunsAsync(EvaluationCard card)
    {
        string id = card.Evaluation.Id;
        if (_graphStore is null || !_authorLatestRunReading.Add(id))
            return;

        try
        {
            var trials = TrialTable.ReadTrials(KustoTable.Read(await _graphStore.QueryAsync(TrialTable.TrialsForEvaluationQuery(id, 50), CancellationToken.None).ConfigureAwait(true)));
            var runs = RunTable.Group(trials, DateTimeOffset.UtcNow);
            var trialIds = runs.SelectMany(run => run.Trials).Select(trial => trial.TrialId).ToArray();
            IReadOnlyList<maas.Data.TrialStepRow> steps = trialIds.Length == 0
                ? Array.Empty<maas.Data.TrialStepRow>()
                : TrialTable.ReadSteps(KustoTable.Read(await _graphStore.QueryAsync(TrialTable.StepsForTrialsQuery(trialIds), CancellationToken.None).ConfigureAwait(true)));
            // Every recorded cost of each trial, its loading and waiting steps included, from each attempt's latest row, and the judge's apart.
            var spent = steps.GroupBy(step => step.TrialId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group =>
                {
                    var latestRows = TrialStepAttempts.Latest(group);
                    return (TrialStepAttempts.Spent(latestRows), TrialLines.JudgeSpent(latestRows));
                }, StringComparer.Ordinal);
            var byTrial = steps.GroupBy(step => step.TrialId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var records = RunsTable.ReadRuns(KustoTable.Read(await _graphStore.QueryAsync(RunsTable.ForEvaluationQuery(id), CancellationToken.None).ConfigureAwait(true)))
                .GroupBy(row => row.RunId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.OrderBy(row => row.RecordedAt).Last(), StringComparer.Ordinal);
            var read = runs.Select(run => new AuthorRun(run,
                RunTable.Questions(run, run.Trials.SelectMany(trial => byTrial.TryGetValue(trial.TrialId, out var own) ? own : Array.Empty<maas.Data.TrialStepRow>()), card.Evaluation.Benchmark?.QuestionIds),
                spent,
                records.TryGetValue(run.RunId, out var runRecord) ? runRecord : null,
                byTrial)).ToArray();
            // What full context would have sent for each question: its user's whole history, in one read for every run.
            var asked = read.SelectMany(run => run.Questions.SelectMany(question => question.Answers.Select(answer => (User: LongMemEvalHistory.UserIdFor(answer.TrialId, question.QuestionId), answer.TurnId))))
                .Where(pair => pair.User.Length > 0).ToArray();
            if (asked.Length > 0)
            {
                var history = TokenReduction.ReadHistory(KustoTable.Read(await _graphStore.QueryAsync(
                    TokenReduction.HistoryQuery(asked.Select(pair => pair.User).Distinct(StringComparer.Ordinal).ToArray(),
                        asked.Select(pair => pair.TurnId).Where(turn => turn.Length > 0).Distinct(StringComparer.Ordinal).ToArray()),
                    CancellationToken.None).ConfigureAwait(true)));
                read = read.Select(run => run with { HistoryTokens = history }).ToArray();
            }
            // The rates a run's savings are priced at, read once and kept, as the chat's Cost line keeps them.
            await ReadRatesBestEffortAsync().ConfigureAwait(true);
            _authorRuns[id] = (read, DateTimeOffset.UtcNow);
            ForgetMemoryReadWhilePlaying(runs.SelectMany(run => run.Trials));
        }
        catch (Exception exception)
        {
            // Said on the footer too, with when the runs were last read, since the runs on screen keep the status that read gave them.
            string line = RunReview.UnreadLine(card.DisplayName, _authorRuns.TryGetValue(id, out var last) ? last.ReadAt : null, DescribeReadFailure("Evaluation", exception));
            SetFooterPageLine(AppTab.Evaluations, line);
            ReportFooterActivityFailure(line);
            return;
        }
        finally
        {
            _authorLatestRunReading.Remove(id);
        }

        DrawAuthorDetail(card);
        await RecordFinishedReportsAsync(card);
        await FindFinishedChallengesAsync(card);
    }

    // What each trial user remembered, read once when its question is opened; the page redraws when it arrives.
    private readonly Dictionary<string, TrialMemory> _authorMemory = new(StringComparer.Ordinal);
    private readonly HashSet<string> _authorMemoryReading = new(StringComparer.Ordinal);
    // The trial users whose memory was read while their trial still played, by user id, each with its trial.
    private readonly Dictionary<string, string> _authorMemoryReadWhilePlaying = new(StringComparer.Ordinal);

    // A memory read while its trial played is let go once the trial has finished, so the next draw reads it whole.
    private void ForgetMemoryReadWhilePlaying(IEnumerable<TrialRow> trials)
    {
        var finished = trials.Where(trial => TrialStatuses.IsFinished(trial.Status)).Select(trial => trial.TrialId).ToHashSet(StringComparer.Ordinal);
        foreach (string userId in _authorMemoryReadWhilePlaying.Where(entry => finished.Contains(entry.Value)).Select(entry => entry.Key).ToArray())
        {
            _authorMemory.Remove(userId);
            _authorMemoryReadWhilePlaying.Remove(userId);
        }
    }


    private async Task ReadAuthorMemoryAsync(EvaluationCard card, string userId)
    {
        if (_graphStore is null || !_authorMemoryReading.Add(userId))
            return;
        try
        {
            var turns = KustoTable.Read(await _graphStore.QueryAsync(TrialMemory.TurnsQuery(userId), CancellationToken.None).ConfigureAwait(true));
            var parts = KustoTable.Read(await _graphStore.QueryAsync(TrialMemory.GraphQuery(userId), CancellationToken.None).ConfigureAwait(true));
            _authorMemory[userId] = TrialMemory.Read(turns, parts);
        }
        catch (Exception exception)
        {
            _log.Warn($"The memory of {userId} could not be read: {DescribeReadFailure("Evaluation", exception)}");
            _authorMemory[userId] = TrialMemory.Empty;
        }
        finally
        {
            _authorMemoryReading.Remove(userId);
        }
        DrawAuthorDetail(card);
    }

    // The word looked for in each question's history, by the question's path, kept across redraws.
    private readonly Dictionary<string, string> _authorSearch = new(StringComparer.Ordinal);

    // How tall a conversation's window is, and so how wide its graph's square.
    private const double AuthorConversationHeight = 240;
    private static readonly Color AuthorUserGraphColor = Color.FromArgb(0xFF, 0x5F, 0xB4, 0xF0);
    // An edge's verb in a softer blue and italic, so it reads apart from the white node names.
    private static readonly Color AuthorGraphVerbColor = Color.FromArgb(0xFF, 0x9C, 0xC4, 0xEC);

    // A conversation's graph in a square, the word looked for lit white; a node or verb pressed is looked for as the search box looks,
    // so the turns that made it, or say it, stand out, and pressed again it is let go.
    // light draws it for a white box: dark labels, and the lit piece in the page's blue rather than white; litNames holds the names an expanded line lights.
    private static Canvas AuthorGraphSketch(IReadOnlyList<TrialGraphPart> parts, double side, string word, bool light, IReadOnlySet<string> litNames, Action<string> pick)
    {
        var bright = light ? AuthorSelectedColor : Colors.White;
        void Pickable(FrameworkElement element, string name)
        {
            element.Tapped += (_, args) => { args.Handled = true; pick(name); };
            ToolTipService.SetToolTip(element, $"Press to show where {name} came from");
        }
        bool Lit(string name) => word.Length > 0 && string.Equals(name, word, StringComparison.OrdinalIgnoreCase) || litNames.Contains(name);
        var ink = new SolidColorBrush(AuthorUserGraphColor);

        var layout = GraphSketch.Layout(parts, side, side);
        var canvas = new Canvas { Width = side, Height = side };
        foreach (var edge in layout.Edges)
        {
            bool lit = Lit(edge.Type);
            canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = edge.From.X, Y1 = edge.From.Y, X2 = edge.To.X, Y2 = edge.To.Y, Stroke = lit ? new SolidColorBrush(bright) : ink, StrokeThickness = lit ? 2 : 1, Opacity = lit ? 1 : 0.6 });
            var verb = AuthorText(edge.Type, StyleSizes.ChartLabel, lit ? bright : AuthorGraphVerbColor, selectable: false);
            verb.FontStyle = Windows.UI.Text.FontStyle.Italic;
            Canvas.SetLeft(verb, (edge.From.X + edge.To.X) / 2 - 10);
            Canvas.SetTop(verb, (edge.From.Y + edge.To.Y) / 2 - 7);
            Pickable(verb, edge.Type);
            canvas.Children.Add(verb);
        }
        foreach (var node in layout.Nodes)
        {
            bool lit = Lit(node.Name);
            double size = lit ? 12 : 8;
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size, Height = size, Fill = lit ? new SolidColorBrush(bright) : ink };
            Canvas.SetLeft(dot, node.X - size / 2);
            Canvas.SetTop(dot, node.Y - size / 2);
            Pickable(dot, node.Name);
            canvas.Children.Add(dot);
            var label = AuthorText(node.Name, StyleSizes.Hint, light ? AuthorHeadingColor : Colors.White, selectable: false);
            if (lit)
                label.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
            Canvas.SetLeft(label, node.X + 6);
            Canvas.SetTop(label, node.Y - 8);
            Pickable(label, node.Name);
            canvas.Children.Add(label);
        }
        return canvas;
    }

    // How far a turn that does not hold the word looked for fades: still readable, plainly behind the ones that do.
    private const double AuthorDimmedOpacity = 0.6;

    // How far a turn sits in from its side, so the user's turns read at the left and the assistant's at the right, as in a chat.
    private const double AuthorChatInset = 48;

    // light draws each session white with black letters, for a dark question that opens onto its own blue; its heading is then a point under the
    // question's. filtered hides the sessions and turns the word is not in, rather than dimming them, and expands the sessions it is in.
    private FrameworkElement AuthorNested(EvaluationBox question, TrialMemory? memory = null, string? path = null, Action? redraw = null, bool remembers = false, string word = "", string? wait = null, string? response = null, bool light = false, bool filtered = false)
    {
        var sessions = new StackPanel { Spacing = 8 };
        bool filtering = filtered && word.Length > 0;
        foreach (var session in question.Children)
        {
            if (filtering && !HistorySearch.InSession(session, word))
                continue;
            // The wait is a step of its own, drawn between the loaded history and the session that asks.
            if (wait is not null && session.Detail.EndsWith(EvaluationStructure.AskedSession, StringComparison.Ordinal))
                sessions.Children.Add(AuthorStepLine(wait));
            var conversations = new StackPanel { Spacing = 6 };
            foreach (var conversation in session.Children)
            {
                // The conversation as a chat draws it, in a window of fixed height that scrolls, beside a square of the same height holding the
                // one graph the user's turns made in this trial's memory.
                string conversationPath = $"{path ?? question.Heading}/{session.Heading}/{conversation.Heading}";
                bool drawsGraph = remembers && memory is not null;
                var chat = new StackPanel { Spacing = 2, Padding = new Thickness(0, 0, 14, 0) };
                var drawn = new List<TrialGraphPart>();
                // The words of each expanded line, so its nodes light in the graph beside it.
                var openedTurns = new List<(string Said, IReadOnlyList<TrialGraphPart> Parts)>();

                foreach (var turn in conversation.Children)
                {
                    // Only an assistant's line sits at the right; the user's, and the question, which the user asks, sit at the left.
                    bool isUser = !turn.Detail.StartsWith("Assistant: ", StringComparison.Ordinal);
                    bool isQuestion = turn.Detail.StartsWith("Prompt (the question): ", StringComparison.Ordinal);
                    string said = turn.Detail[(turn.Detail.IndexOf(": ", StringComparison.Ordinal) + 2)..];
                    string? transcriptId = drawsGraph ? memory!.TranscriptIdFor(isUser, said) : null;
                    IReadOnlyList<TrialGraphPart> parts = transcriptId is null ? Array.Empty<TrialGraphPart>() : memory!.PartsOf(transcriptId, isUser ? TrialMemory.UserAuthor : TrialMemory.EveAuthor);
                    if (isUser)
                        drawn.AddRange(parts);

                    // The history's turns keep LongMemEval's User and Assistant, its assistant not being Eve; the question is a Prompt with Eve's Response,
                    // as eve-documentation/DECISIONS.md#decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer names a turn.
                    string turnPath = $"{conversationPath}/{turn.Heading}";
                    if (_authorOpen.Contains(turnPath))
                        openedTurns.Add((said, parts));
                    var bubble = AuthorLine(isQuestion ? "Prompt" : isUser ? "User" : "Assistant", said, turnPath, dark: false, size: light ? 10 : 11, pressed: redraw);
                    bubble.Margin = isUser ? new Thickness(0, 0, AuthorChatInset, 0) : new Thickness(AuthorChatInset, 0, 0, 0);
                    bool holds = HistorySearch.Holds(turn.Detail, word) || HistorySearch.Made(parts, word);
                    if (filtering && !holds && !isQuestion)
                        continue;
                    if (word.Length > 0)
                        bubble.Opacity = holds ? 1 : AuthorDimmedOpacity;
                    if (parts.Count > 0)
                        ToolTipService.SetToolTip(bubble, TrialMemory.Line(parts));
                    chat.Children.Add(bubble);
                    if (isQuestion && response is { Length: > 0 })
                    {
                        var answered = AuthorLine("Response", response, $"{conversationPath}/{turn.Heading}/response", dark: false, size: StyleSizes.Hint);
                        answered.Margin = new Thickness(AuthorChatInset, 0, 0, 0);
                        if (word.Length > 0)
                            answered.Opacity = HistorySearch.Holds(response, word) ? 1 : AuthorDimmedOpacity;
                        ToolTipService.SetToolTip(answered, "The response, in the first pass's Persistent trial");
                        chat.Children.Add(answered);
                    }
                }

                var window = new Grid { ColumnSpacing = 16, Margin = new Thickness(AuthorExpandIndent, 0, 0, 0) };
                window.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                window.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                window.Children.Add(new ScrollViewer { Content = chat, Height = AuthorConversationHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark });

                var graph = new StackPanel { Spacing = 4, Width = AuthorConversationHeight };
                if (drawsGraph)
                {
                    var parts = drawn.DistinctBy(part => (part.Source, part.Type, part.Target)).OrderBy(part => part.IsEdge).ThenBy(part => part.Source, StringComparer.Ordinal).ToArray();
                    graph.Children.Add(parts.Length == 0
                        ? AuthorText("No nodes or edges from these turns.", StyleSizes.Hint, light ? AuthorDetailColor : AuthorDarkDetailColor)
                        : AuthorGraphSketch(parts, AuthorConversationHeight, word, light, GraphSketch.NamesIn(parts, openedTurns), picked =>
                        {
                            // Pressed again, the lit piece is let go.
                            string key = path ?? question.Heading;
                            _authorSearch[key] = string.Equals(_authorSearch.GetValueOrDefault(key, string.Empty), picked, StringComparison.OrdinalIgnoreCase) ? string.Empty : picked;
                            redraw?.Invoke();
                        }));
                }
                else
                {
                    graph.Children.Add(AuthorText(!remembers ? "No graph: no Persistent trial has run" : "Graph: reading the Persistent trial's memory…", StyleSizes.Hint, light ? AuthorDetailColor : AuthorDarkDetailColor, selectable: false));
                }
                Grid.SetColumn(graph, 1);
                window.Children.Add(graph);
                UIElement turns = window;

                // The copy is the whole conversation as text, each turn in full, under its session's date, ready to paste into a review.
                string copy = $"{AuthorSessionName(session)} · {session.Detail}\n{conversation.Heading} · {conversation.Detail}\n\n"
                    + string.Join("\n\n", conversation.Children.Select(turn => $"{turn.Heading}: {turn.Detail}"));
                conversations.Children.Add(session.Children.Count == 1
                    ? turns
                    : AuthorConversation(conversation, turns, copy, conversationPath));
                if (session.Children.Count == 1)
                {
                    if (filtering)
                        _authorOpen.Add(conversationPath + "/turns");
                    sessions.Children.Add(AuthorSessionBox(session, conversations, copy, conversationPath + "/turns", light));
                }
            }

            if (session.Children.Count != 1)
                sessions.Children.Add(AuthorSessionBox(session, conversations, null, null, light));
        }

        return sessions;
    }

    // A step that is not a turn, such as the wait before the question: a thin outlined line with a stopwatch, so it reads as part of the sequence
    // and not as something said.
    private static Border AuthorStepLine(string line) => new()
    {
        BorderBrush = new SolidColorBrush(AuthorBorderColor),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 3, 10, 3),
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = "\uE916", FontSize = StyleSizes.Body, Foreground = new SolidColorBrush(AuthorDetailColor), VerticalAlignment = VerticalAlignment.Center },
                AuthorText(line, StyleSizes.Body, AuthorDetailColor, selectable: false)
            }
        }
    };

    // A session in dark blue between white lines, so the boxes alternate; its name, date and copy share one line, which expands its turns when
    // it holds one conversation, each conversation having its own line when it holds more.
    private Border AuthorSessionBox(EvaluationBox session, UIElement conversations, string? copy, string? openPath, bool light = false)
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement title = openPath is null
            ? AuthorSessionLine(session, light)
            : AuthorExpandLine(AuthorSessionLine(session, light), conversations, dark: !light, path: openPath);
        title.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(title);
        if (copy is not null)
        {
            var copyButton = AuthorCopyButton(copy);
            Grid.SetColumn(copyButton, 1);
            line.Children.Add(copyButton);
        }
        return new Border
        {
            Background = new SolidColorBrush(light ? Colors.White : AuthorSelectedColor),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4, 10, 6),
            Child = new StackPanel { Spacing = 4, Children = { line, conversations } }
        };
    }

    // A session by its own name, "Session 1"
    private static string AuthorSessionName(EvaluationBox session) => session.Heading;

    private static TextBlock AuthorSessionLine(EvaluationBox session, bool light = false)
    {
        var line = new TextBlock { FontSize = light ? 10 : 13, Foreground = new SolidColorBrush(light ? AuthorHeadingColor : Colors.White), TextWrapping = TextWrapping.Wrap };
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = AuthorSessionName(session) + ": ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = session.Detail, Foreground = new SolidColorBrush(light ? AuthorDetailColor : AuthorDarkDetailColor) });
        return line;
    }

    private Button AuthorCopyButton(string copy)
    {
        var copyButton = new Button { Content = new FontIcon { Glyph = "\uE8C8", FontSize = StyleSizes.Body }, Padding = new Thickness(5, 3, 5, 3), VerticalAlignment = VerticalAlignment.Top };
        ToolTipService.SetToolTip(copyButton, "Copy this conversation with every turn in full");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copyButton, "Copy this conversation");
        copyButton.Click += (sender, _) => CopyTextToClipboard(copy, "the conversation", sender);
        return copyButton;
    }

    // One of several conversations in a session: its line, which expands and collapses its turns and stays as the owner leaves it, and its
    // copy.
    private StackPanel AuthorConversation(EvaluationBox conversation, UIElement turns, string copy, string path)
    {
        var line = new Grid();
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var expander = AuthorExpandLine(AuthorText($"{conversation.Heading} · {conversation.Detail}", StyleSizes.Body, AuthorDarkDetailColor, selectable: false), turns, dark: true, path: path + "/turns");
        expander.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(expander);
        var copyButton = AuthorCopyButton(copy);
        Grid.SetColumn(copyButton, 1);
        line.Children.Add(copyButton);
        return new StackPanel { Spacing = 4, Children = { line, turns } };
    }

    // Where what an expanding line opens starts: under its words, as its chevron now sits after them.
    private const double AuthorExpandIndent = 0;

    // Down while collapsed and up while expanded, at the right of its line, as the menu's groups show it.
    private static string AuthorChevron(bool open) => Controls.ExpandingBox.Chevron(open);

    // A chevron and its line, such as a session's; pressing it expands or collapses the content, which starts collapsed and, with a path,
    // stays as the owner left it when a run's progress draws the page again.

    private Button AuthorExpandLine(UIElement label, UIElement content, bool dark = false, string? path = null)
    {
        bool open = path is not null && _authorOpen.Contains(path);
        content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var ink = dark ? AuthorDarkDetailColor : AuthorDetailColor;
        var chevron = new FontIcon { Glyph = AuthorChevron(open), FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(ink), VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, chevron } }
        };
        if (dark)
            KeepHoverReadable(button, AuthorSelectedHoverColor, Colors.White);
        button.Click += (_, _) =>
        {
            bool opening = content.Visibility != Visibility.Visible;
            content.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = AuthorChevron(opening);
            if (path is null)
                return;
            if (opening)
                _authorOpen.Add(path);
            else
                _authorOpen.Remove(path);
        };
        return button;
    }

    // Selectable for Control C, except text on a line that expands when pressed, since a selectable block takes the press that opens the box; that
    // text is copied with the box's own Copy.
    private static TextBlock AuthorText(string text, double size, Color color, bool selectable = true)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = new SolidColorBrush(color),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = selectable
        };
        if (selectable)
            Controls.TripleClickSelect.Attach(block);
        return block;
    }
}

// A checked box's check box stands outside it at the left, where it stood inside, and the box starts to its right, as Deploy's rows draw it.
internal static class OutsideCheckBox
{
    // The box's edge before the check box and the gap after it, Deploy's DeployColumnLayout.BoxEdgeWidth and the 6 after its check box.
    public static readonly Thickness Margin = new(maas.Deploy.DeployColumnLayout.BoxEdgeWidth, 6, 6, 0);

    public static FrameworkElement WithCheckBoxOutside(this FrameworkElement box, CheckBox? check)
    {
        if (check is null)
            return box;
        // The app's implicit check box style applies; light, because the box no longer stands under it.
        check.MinWidth = 0;
        check.Padding = new Thickness(0);
        check.RequestedTheme = ElementTheme.Light;
        check.Margin = Margin;
        check.VerticalAlignment = VerticalAlignment.Top;
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        Grid.SetColumn(box, 1);
        row.Children.Add(check);
        row.Children.Add(box);
        return row;
    }
}

// A box's badge hangs off its bottom-right corner through Controls.CornerBadged, the one placement code and XAML share.
internal static class CornerBadge
{
    public const double Overhang = Controls.CornerBadged.Overhang;
    public const double OverhangRight = Overhang;
    public const double ClearAbove = Controls.CornerBadged.ClearAbove;

    public static FrameworkElement WithCornerBadge(this FrameworkElement box, Controls.StatusBadge? badge)
        => badge is null ? box : new Controls.CornerBadged { Children = { box }, Badge = badge };

    // A box with no badge given the height and the room below that a badged one has, so badged and unbadged boxes in one list space alike.
    public static Border WithoutCornerBadge(this Border box)
    {
        box.Padding = new Thickness(box.Padding.Left, box.Padding.Top, box.Padding.Right, box.Padding.Bottom + ClearAbove);
        box.Margin = new Thickness(box.Margin.Left, box.Margin.Top, box.Margin.Right, box.Margin.Bottom + Overhang * 2);
        return box;
    }
}
