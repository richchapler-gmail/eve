using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas;

// History, Run and Conversation: each opened by a press rather than a box expanding.
public sealed partial class MainWindow
{
    // How much of a response Run shows before Question shows it whole.
    private const int RunResponseLength = 400;

    // Whether the footer's line holds the newest run's playing steps, so it is cleared when that run finishes and not otherwise.
    private bool _historyPlayingOnFooter;

    // The runs whose heading was pressed, each flipped from where it starts on History.
    private readonly HashSet<string> _historyPressed = new(StringComparer.Ordinal);

    // The run checked on Evaluation, by evaluation id; RunReview.CheckedRunId falls back to the newest.
    private readonly Dictionary<string, string> _historyChecked = new(StringComparer.Ordinal);

    private async void HistoryTabButton_Click(object sender, RoutedEventArgs e) => await OpenEvaluationsPageAsync(AppTab.History);

    // Run opens on the latest run, unless a run was pressed in Runs.
    private async void RunTabButton_Click(object sender, RoutedEventArgs e)
    {
        _breadcrumbRunId = null;
        await OpenEvaluationsPageAsync(AppTab.Run);
    }

    private async System.Threading.Tasks.Task OpenEvaluationsPageAsync(AppTab tab)
    {
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(tab);
                PrepareEvaluationsControls();
                DrawAuthorDetail(null);
            },
            () => RunFooterActivityAsync("Evaluation", "Reading evaluations", () => RefreshEvaluationsAsync()));
    }

    private void OpenRun(string runId)
    {
        _breadcrumbRunId = runId;
        _breadcrumbQuestionId = null;
        ShowTab(AppTab.Run);
        DrawAuthorDetail(null);
    }

    // A question's chevron in Run opens the conversation it was asked after.
    private void OpenConversation(string questionId)
    {
        _conversationFromQuestions = null;
        _breadcrumbQuestionId = questionId;
        ShowTab(AppTab.Conversation);
        DrawAuthorDetail(null);
    }

    // The chosen evaluation's runs, newest first, or null with the page's status saying why there are none to show.
    private List<AuthorRun>? RunReviewRuns(TextBlock status)
    {
        status.Visibility = Visibility.Visible;
        var card = SelectedEvaluationCard();
        if (card is null)
        {
            status.Visibility = Visibility.Collapsed;
            return null;
        }
        ReadAuthorRunsWhenDue(card);
        if (!_authorRuns.TryGetValue(card.Evaluation.Id, out var read))
        {
            status.Text = $"Reading the runs of {card.DisplayName}…";
            return null;
        }
        if (read.Runs.Count == 0)
        {
            status.Text = $"{card.DisplayName} has not been run yet.";
            return null;
        }
        status.Visibility = Visibility.Collapsed;
        return read.Runs.ToList();
    }

    // The breadcrumb's run, or the latest while none is chosen.
    private int RunReviewRunIndex(List<AuthorRun> runs)
        => Math.Max(0, runs.FindIndex(run => run.Run.RunId == _breadcrumbRunId));

    // Every evaluation as a box of its own headed by its name: the chosen one open with its runs inside, each other one closed beneath it and chosen by
    // opening it. The boxes keep the order evaluations were made in, newest first, whichever is open, so choosing one never moves the list. Each has a
    // check box outside it, as each run does, and Delete acts on what is checked.
    private void DrawHistoryPage()
    {
        DrawChosenEvaluationRuns();
        var drawn = HistoryContentPanel.Children.ToList();
        HistoryContentPanel.Children.Clear();
        string? chosenId = SelectedEvaluationCard()?.Evaluation.Id;
        foreach (var card in _evaluations)
        {
            string id = card.Evaluation.Id;
            bool open = id == chosenId;
            var runs = new StackPanel { Spacing = 8 };
            if (open)
                foreach (var element in drawn)
                    runs.Children.Add(element);
            var box = new Controls.ExpandingBox { Title = card.DisplayName, Reference = EvaluationRunsLine(card), IsExpanded = open, Body = runs };
            box.RegisterPropertyChangedCallback(Controls.ExpandingBox.IsExpandedProperty, (_, _) =>
            {
                if (box.IsExpanded && id != SelectedEvaluationCard()?.Evaluation.Id)
                    ChooseEvaluation(id);
            });
            var check = new CheckBox { IsChecked = id == _historyCheckedEvaluationId };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, "Check " + card.DisplayName);
            check.Click += (_, _) =>
            {
                _historyCheckedEvaluationId = _historyCheckedEvaluationId == id ? null : id;
                _historyChecked.Clear();
                DrawHistoryPage();
            };
            HistoryContentPanel.Children.Add(box.WithCheckBoxOutside(check));
        }
    }

    // The evaluation checked on Evaluation, for Delete; a checked run unchecks it, as checking it unchecks the runs.
    private string? _historyCheckedEvaluationId;

    // "3 runs", or nothing while its runs are unread.
    private string EvaluationRunsLine(EvaluationCard card)
        => _authorRuns.TryGetValue(card.Evaluation.Id, out var read) && read.Runs is { } runs
            ? runs.Count switch { 0 => "not run yet", 1 => "1 run", int count => $"{count} runs" }
            : string.Empty;

    private void DrawChosenEvaluationRuns()
    {
        HistoryContentPanel.Children.Clear();
        // The Evaluation page's controls, so an evaluation is made, changed, reported and played from here, on the canvas's top bar at the right of
        // the evaluation they act on.
        EvaluationActionsPanel.Children.Clear();
        // Re-Run first, the page's most used, with Cancel beside it; then New, Edit and Delete, what makes and changes an evaluation; Report; Refresh last.
        var create = StandardButtons.Create("\uE710", "New", "Make an evaluation: a source and how many questions, or no source for an empty one built in the editor");
        create.Click += (sender, args) => NewEvaluationButton_Click(sender, args);
        var refresh = StandardButtons.Create("\uE72C", "Refresh", "Read the evaluations again");
        refresh.Click += (sender, args) => RefreshEvaluationsButton_Click(sender, args);
        if (SelectedEvaluationCard() is { } playable)
            EvaluationActionsPanel.Children.Add(AuthorNewRunButton(playable));
        var cancel = StandardButtons.Create("\uE711", "Cancel", "Cancel the checked run: every trial of it not yet finished stops");
        cancel.IsEnabled = false;
        EvaluationActionsPanel.Children.Add(cancel);
        EvaluationActionsPanel.Children.Add(create);
        // Delete acts on what is checked, a run or a whole evaluation, as Cancel acts on the checked run; nothing checked, nothing to delete.
        var delete = StandardButtons.Create("\uE74D", "Delete", "Check a run or an evaluation to delete it");
        delete.IsEnabled = false;
        if (_evaluations.FirstOrDefault(evaluation => evaluation.Evaluation.Id == _historyCheckedEvaluationId) is { } checkedEvaluation)
        {
            delete.IsEnabled = true;
            ToolTipService.SetToolTip(delete, $"Delete {checkedEvaluation.DisplayName} with its runs, trials, scores, reports and its trial users' memories; asks first");
            delete.Click += async (_, _) =>
            {
                _historyCheckedEvaluationId = null;
                await DeleteAuthorEvaluationAsync(checkedEvaluation);
            };
        }
        List<FrameworkElement> changes = SelectedEvaluationCard() is { } chosen ? AuthorEvaluationButtons(chosen, withDelete: false) : [];
        // Edit, then Delete, then Report and its arrow.
        foreach (var button in changes.Take(1))
            EvaluationActionsPanel.Children.Add(button);
        EvaluationActionsPanel.Children.Add(delete);
        foreach (var button in changes.Skip(1))
            EvaluationActionsPanel.Children.Add(button);
        EvaluationActionsPanel.Children.Add(refresh);
        if (RunReviewRuns(HistoryStatusTextBlock) is not { } runs || SelectedEvaluationCard() is not { } card)
        {
            // An evaluation never run shows its first run as a ghost, so the page says what comes next rather than standing empty.
            if (SelectedEvaluationCard() is { } unrun && _authorRuns.TryGetValue(unrun.Evaluation.Id, out var read) && read.Runs.Count == 0)
            {
                HistoryStatusTextBlock.Visibility = Visibility.Collapsed;
                var ghost = RunReviewBox("Run 1 · not run yet", null,
                    AuthorText("Run, above, plays it; its scores appear here beside the published ones.", StyleSizes.Body, AuthorDetailColor));
                ghost.Opacity = 0.55;
                HistoryContentPanel.Children.Add(ghost.WithCornerBadge(new Controls.StatusBadge { State = Controls.BadgeState.Pending, Text = "PENDING" }));
            }
            return;
        }
        string? checkedRunId = _historyCheckedEvaluationId is null
            ? RunReview.CheckedRunId(runs.Select(run => run.Run.RunId).ToArray(), _historyChecked.GetValueOrDefault(card.Evaluation.Id))
            : null;
        if (runs.FirstOrDefault(run => run.Run.RunId == checkedRunId) is { } toDelete && TrialStatuses.IsFinished(toDelete.Run.Status))
        {
            string named = AuthorRunHeading(toDelete, runs.Count - runs.IndexOf(toDelete));
            delete.IsEnabled = true;
            ToolTipService.SetToolTip(delete, $"Delete {named}: its trials, scores and reports, and its trial users' memories; asks first");
            delete.Click += async (_, _) => await DeleteRunAsync(card, toDelete, named);
        }
        // A playing run's steps own the footer's line until it finishes, and then give it up.
        if (runs.Count > 0 && TrialStatuses.IsFinished(runs[0].Run.Status) && _historyPlayingOnFooter)
        {
            _historyPlayingOnFooter = false;
            SetFooterPageLine(AppTab.History, string.Empty);
        }
        if (runs.FirstOrDefault(run => run.Run.RunId == checkedRunId) is { } checkedRun && !TrialStatuses.IsFinished(checkedRun.Run.Status))
        {
            cancel.IsEnabled = true;
            cancel.Click += async (_, _) =>
            {
                cancel.IsEnabled = false;
                if (await CancelTrialsAsync(checkedRun.Run.Trials, ReportFooterResult, ReportFooterActivityFailure).ConfigureAwait(true) is not null)
                    _authorRuns.Remove(card.Evaluation.Id);
                DrawHistoryPage();
            };
        }
        string ModelsOf(AuthorRun of) => RunReview.Models(of.Run.Trials.Select(trial => trial.Model).FirstOrDefault(model => model.Length > 0) ?? string.Empty,
            of.Run.Trials.Select(trial => trial.JudgeModel).FirstOrDefault(model => model.Length > 0) ?? string.Empty);
        // The newest run names its models, and an older one only where its own differ.
        string newestModels = runs.Count > 0 ? ModelsOf(runs[0]) : string.Empty;
        for (int index = 0; index < runs.Count; index++)
        {
            var run = runs[index];
            string models = ModelsOf(run);
            string shownModels = index == 0 || models != newestModels ? models : string.Empty;
            string runId = run.Run.RunId;
            FrameworkElement? shown = null;
            if (RunReview.Expanded(newest: index == 0, run.Run.Status, _historyPressed.Contains(runId)))
            {
                var body = new StackPanel { Spacing = 6 };
                // The accuracy bars, and at their right what the answers cost against the vendor thread, priced at the answering model's input rate when the
                // run started.
                string answering = run.Run.Trials.Select(trial => trial.Model).FirstOrDefault(id => id.Length > 0) ?? string.Empty;
                decimal? inputRate = _rates?.Resolve(answering, run.Run.StartedAt)?.InputPerMillion;
                var costs = RunReviewCostChart(TokenReduction.RunCostBars(run.TokenPairs(), inputRate, AccuracyRanking.ModelName(answering)),
                    string.Join(" · ", new[] { TokenReduction.ReductionLine(run.TokenPairs()), TokenReduction.RunSavedLine(run.TokenPairs(), inputRate) }.Where(part => part.Length > 0)));
                var ranked = RunReviewBars(card, run);
                if (ranked is not null || costs is not null)
                {
                    // One row, as tall as the accuracy bars; the cost chart stretches to it rather than setting its own height.
                    // The bars take what the cost chart leaves, so a narrow window trims their names rather than pushing the cost chart out of view.
                    var charts = new Grid { ColumnSpacing = 16, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
                    // Each chart in a frame of its own, since they measure different things.
                    // The bars need no heading of their own, their rows name what they score; framed only beside the cost chart, to part the two.
                    if (ranked is not null)
                        charts.Children.Add(costs is null ? ranked : Controls.HeadedFrame.Create(null, ranked, Controls.FrameTone.Light));
                    if (costs is not null)
                    {
                        var costFrame = Controls.HeadedFrame.Create("Cost Comparison", costs, Controls.FrameTone.Light);
                        Grid.SetColumn(costFrame, 1);
                        charts.Children.Add(costFrame);
                    }
                    body.Children.Add(charts);
                }
                // A run still playing has nothing to open yet; a finished one opens its detail on Run, and one that failed says why on its card.
                if (TrialStatuses.IsFinished(run.Run.Status))
                {
                    foreach (string reason in run.Run.Trials.Where(trial => trial.Status == TrialStatuses.Failed && trial.Reason.Length > 0).Select(trial => $"{RunTable.MemoryLabel(trial.MemoryType)}: {trial.Reason}").Distinct())
                        body.Children.Add(AuthorText(reason, StyleSizes.Body, AuthorDetailColor, selectable: true));
                    shown = body.Children.Count > 0 ? body : null;
                }
                else
                {
                    // What each trial is doing now goes to the footer's line, read again with the runs while the run plays, so the box holds the charts.
                    if (index == 0)
                    {
                        _historyPlayingOnFooter = true;
                        // History is the tab this page is drawn on; a line kept for Evaluations was never shown here.
                        SetFooterPageLine(AppTab.History, string.Join(" | ", RunTable.PlayingLines(run.Run, run.Steps, DateTimeOffset.UtcNow)));
                    }
                    // Every step so far, newest on top, so a long load reads as the step it is on and not as nothing happening.
                    var steps = new Controls.StepsBox { Lines = RunTable.StepLines(run.Run, run.Steps, DateTimeOffset.UtcNow), BoxHeight = 180, Framed = false };
                    steps.CopyClick += (button, text) => CopyTextToClipboard(text, "the run's steps", button);
                    body.Children.Add(steps);
                    shown = body;
                }
            }
            // The status as Deploy shows a row's, a badge off the box's corner.
            // One run checked at a time; checking another unchecks this one, and pressing the checked one leaves it checked.
            var check = new CheckBox { IsChecked = runId == checkedRunId };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, "Check " + AuthorRunHeading(run, runs.Count - index));
            check.Click += (_, _) =>
            {
                _historyChecked[card.Evaluation.Id] = runId;
                _historyCheckedEvaluationId = null;
                DrawHistoryPage();
            };
            // How it scored stands at the right, Benchmark Score and Partial Credit together.
            HistoryContentPanel.Children.Add(RunReviewBox(string.Join(" · ", new[] { AuthorRunHeading(run, runs.Count - index), shownModels }.Where(part => part.Length > 0)), RunReviewHeadline(card, run), shown, () =>
            {
                if (!_historyPressed.Remove(runId))
                    _historyPressed.Add(runId);
                DrawHistoryPage();
            }, TrialStatuses.IsFinished(run.Run.Status) ? RunReviewOpen("Detail", "Open this run's detail on Run", () => OpenRun(runId)) : null)
                .WithCornerBadge(RunBadge(card, run)).WithCheckBoxOutside(check));
        }
    }

    // How tall a question's frame may grow: the page's height less the question's heading, so it fills the page and wastes none under it, and never
    // less than the floor in a short window.
    private const double RunQuestionFrameFloor = 240;
    private const double RunQuestionFrameChrome = 110;

    private ScrollViewer RunQuestionScroller(FrameworkElement body)
    {
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        void Fit() => scroller.MaxHeight = Math.Max(RunQuestionFrameFloor, RunPanel.ViewportHeight - RunQuestionFrameChrome);
        void Resized(object sender, SizeChangedEventArgs e) => Fit();
        scroller.Loaded += (_, _) => { Fit(); RunPanel.SizeChanged += Resized; };
        scroller.Unloaded += (_, _) => RunPanel.SizeChanged -= Resized;
        return scroller;
    }

    // A frame that scrolls inside itself and ends at the page's bottom edge, so the selections never run the page past the fold.
    private ScrollViewer RunFoldScroller(FrameworkElement body)
    {
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        void Fit()
        {
            if (scroller.XamlRoot is null || scroller.ActualHeight == 0 && scroller.Visibility == Visibility.Collapsed)
                return;
            double top = scroller.TransformToVisual(RunPanel).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            double room = Math.Max(RunQuestionFrameFloor, RunPanel.ViewportHeight - top - RunFoldMargin);
            if (Math.Abs(scroller.MaxHeight - room) > 1)
                scroller.MaxHeight = room;
        }
        void Resized(object sender, SizeChangedEventArgs e) => Fit();
        scroller.EffectiveViewportChanged += (_, _) => Fit();
        scroller.Loaded += (_, _) => { Fit(); RunPanel.SizeChanged += Resized; };
        scroller.Unloaded += (_, _) => RunPanel.SizeChanged -= Resized;
        return scroller;
    }

    // What is left under the selections' frame: the question box's own bottom edge and the page's.
    private const double RunFoldMargin = 40;

    // "312 of 9,840 tokens packed, 3% of full context", or empty when the question's user had no history read.
    private static string TokensLine(AuthorRun run, string questionId, RunAnswer answer)
        => answer.PackedPrompt.Trim().Length > 0 && run.HistoryTokens.TryGetValue(LongMemEvalHistory.UserIdFor(answer.TrialId, questionId), out int history)
            ? TokenReduction.QuestionLine(TokenReduction.Estimate(answer.PackedPrompt), history, "the vendor thread")
            : string.Empty;

    // Each question of the run, misses first, with every trial's response and whether it matched.
    private void DrawRunPage()
    {
        RunContentPanel.Children.Clear();
        if (RunReviewRuns(RunStatusTextBlock) is not { } runs)
            return;
        var run = runs[RunReviewRunIndex(runs)];
        _breadcrumbRunId = run.Run.RunId;

        foreach (var question in RunReview.MissesFirst(run.Questions))
        {
            // The response first, in the question's own type, then what was expected, then the score and the criteria it is made of.
            var body = new StackPanel { Spacing = 6 };
            foreach (var answer in question.Answers)
            {
                // Only the names are bold. What she said, what was expected and how it scored first, then what she was given. On one line, its
                // paragraph breaks closed up.
                string plain = System.Text.RegularExpressions.Regex.Replace(MarkdownPlainText.Strip(answer.Response), @"\s+", " ").Trim();
                body.Children.Add(RunReviewNamed("Response", plain.Length > RunResponseLength ? plain[..RunResponseLength].TrimEnd() + "…" : plain, StyleSizes.Body));
                body.Children.Add(RunReviewNamed("Expected", question.ExpectedAnswer, StyleSizes.Body));
                body.Children.Add(RunReviewScore(answer));
                if (answer.PackedPrompt.Trim().Length > 0)
                {
                    // No Tokens line:.; Copy All still carries it.
                    body.Children.Add(RunPackedPrompt(answer.PackedPrompt, answer.RecallJson, answer.EnrichError));
                }
            }
            string title = $"Question {question.Number.ToString(CultureInfo.InvariantCulture)}: {question.Prompt.ReplaceLineEndings(" ").Trim()}";
            string questionId = question.QuestionId;
            // Copy All and Conversation in the heading, and the cost on the tally's line, so the white takes the box's whole width.
            var open = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var copy = AuthorWordButton("\uE8C8", "Copy All", "Copy all of this question as text: the question, every answer in full, its score, tokens and packed prompt");
            var shown = question;
            copy.Click += (sender, _) => CopyTextToClipboard(RunReview.CopyText(shown, answer => TokensLine(run, shown.QuestionId, answer)), "all of this question", sender);
            // Evaluation back, then Conversation, in Copy All's own style, each with its icon.
            var toEvaluation = AuthorWordButton("\uE9D5", "Evaluation", "Back to this run's evaluation");
            toEvaluation.Click += (sender, _) => HistoryTabButton_Click(sender, new RoutedEventArgs());
            var toConversation = AuthorWordButton("\uE8BD", "Conversation", "Open the conversation this question was asked after");
            toConversation.Click += (_, _) => OpenConversation(questionId);
            open.Children.Add(toEvaluation);
            open.Children.Add(toConversation);
            open.Children.Add(copy);
            // It scrolls inside its own box, so the next question's heading stays in reach. One frame, the run box's own white; a second border inside
            // it only boxed the box.
            var framed = RunQuestionScroller(body);
            string tally = RunReview.Tally(question.Answers);
            if (question.Answers.Any(answer => answer.JudgeCostUsd is not null))
                tally += (tally.Length > 0 ? " · " : string.Empty) + "Cost: " + CostMoney.Rounded(question.Answers.Sum(answer => answer.JudgeCostUsd ?? 0m));
            RunContentPanel.Children.Add(RunReviewBox(title, tally, framed, action: open));
        }
    }

    // A run's second row: each memory's share of responses that match the expected answer as a bar with its ±2 SD band, among every published
    // result on the same benchmark, so the bar is read against what it is compared with. A run still playing shows the published bars until
    // Eve's arrive.
    private static FrameworkElement? RunReviewBars(EvaluationCard card, AuthorRun run)
    {
        string setting = card.Evaluation.Benchmark?.Flavor ?? string.Empty;
        string model = run.Run.Trials.Select(trial => trial.Model).FirstOrDefault(id => id.Length > 0) ?? string.Empty;
        var ranked = AccuracyRanking.Rank(AuthorAccuracyByMemory(card, run), model, setting);
        if (!ranked.Any(row => row.IsEve) && (TrialStatuses.IsFinished(run.Run.Status) || ranked.Count == 0))
            return null;
        var partial = card.Evaluation.PlayedTrials
            .Select(memory => (Name: EvaluationWords.MemoryShortName(memory), Accuracy: BenchmarkAccuracy.PartialOverPasses(run.Run.Trials
                .Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory))
                .Select(trial => run.AnswersOf(trial.TrialId)))))
            .ToArray();
        var memories = card.Evaluation.PlayedTrials.Select(EvaluationWords.MemoryShortName).ToArray();
        var groups = AccuracyRanking.Grouped(ranked, memories, partial);
        // Eve's scores open; the studies' never change, so they wait collapsed beneath.
        var panel = new StackPanel { Spacing = 4 };
        var own = groups.Where(group => group.Name != AccuracyRanking.Aggregated).ToArray();
        if (own.Length > 0)
            panel.Children.Add(AuthorRankingTable(own));
        if (groups.FirstOrDefault(group => group.Name == AccuracyRanking.Aggregated) is { } studies)
        {
            // A heading in the table's own light ink, pressed to show the studies and pressed again to hide them.
            var table = AuthorRankingTable([studies with { Name = string.Empty }]);
            table.Visibility = Visibility.Collapsed;
            var glyph = new FontIcon { Glyph = "\uE70D", FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(AuthorDetailColor), VerticalAlignment = VerticalAlignment.Center };
            var name = AuthorText(AccuracyRanking.Aggregated, StyleSizes.Body, AuthorDetailColor, selectable: false);
            name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var count = AuthorText(studies.Rows.Count == 1 ? "1 published result" : $"{studies.Rows.Count.ToString(CultureInfo.InvariantCulture)} published results", StyleSizes.Hint, AuthorDetailColor, selectable: false);
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 2), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { name, count, glyph } };
            heading.Tapped += (_, _) =>
            {
                bool open = table.Visibility != Visibility.Visible;
                table.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                glyph.Glyph = open ? "\uE70E" : "\uE70D";
            };
            panel.Children.Add(heading);
            panel.Children.Add(table);
        }
        else
        {
            // Said rather than left out, so a missing comparison reads as none held and not as something broken.
            var none = AuthorText($"{AccuracyRanking.Aggregated}: none held for {PublishedResults.BenchmarkOf(setting)} yet", StyleSizes.Hint, AuthorDetailColor, selectable: false);
            none.Margin = new Thickness(0, 6, 0, 2);
            panel.Children.Add(none);
        }
        return panel;
    }

    // When a run succeeded, its best memory's verdicts, score and place, so a collapsed run says how it went; empty otherwise.
    private static string RunReviewHeadline(EvaluationCard card, AuthorRun run)
    {
        if (run.Run.Status != TrialStatuses.Succeeded)
            return string.Empty;
        string model = run.Run.Trials.Select(trial => trial.Model).FirstOrDefault(id => id.Length > 0) ?? string.Empty;
        var ranked = AccuracyRanking.Rank(AuthorAccuracyByMemory(card, run), model, card.Evaluation.Benchmark?.Flavor ?? string.Empty);
        if (ranked.FirstOrDefault(row => row.IsEve) is not { } best)
            return string.Empty;
        string memory = best.Name;
        var answers = card.Evaluation.PlayedTrials
            .Where(played => EvaluationWords.MemoryShortName(played) == memory)
            .SelectMany(played => run.Run.Trials.Where(trial => trial.MemoryType == EvaluationWords.MemoryType(played)))
            .SelectMany(trial => run.AnswersOf(trial.TrialId))
            .ToArray();
        return RunReview.Headline(memory, answers, ranked);
    }

    // What the vendor thread would have sent, then what the run's answers sent, as two upright bars as tall as the accuracy bars beside them, each with
    // its dollars over it and its tokens under it; the reduction and the saving are on hover. Null when no question had a history to compare with.
    private static FrameworkElement? RunReviewCostChart(IReadOnlyList<CostBar> bars, string hover)
    {
        if (bars.Count == 0)
            return null;
        double most = Math.Max(1, bars.Max(bar => bar.Tokens));
        // Short and at the top, so the chart does not stretch with the accuracy beside it.
        var chart = new Grid { ColumnSpacing = 20, VerticalAlignment = VerticalAlignment.Top, Height = 120 };
        chart.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scaled = new List<(Border Bar, TextBlock Price, double Share)>();
        for (int index = 0; index < bars.Count; index++)
        {
            var bar = bars[index];
            bool eve = bar.Label == Controls.EveName.Text;
            chart.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var price = AuthorText(bar.Dollars is decimal dollars ? "$" + dollars.ToString("0.0000", CultureInfo.InvariantCulture) : "unpriced", StyleSizes.Body, eve ? AuthorRankEveColor : AuthorHeadingColor, selectable: false);
            price.HorizontalAlignment = HorizontalAlignment.Center;
            price.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var block = new Border
            {
                Width = 48,
                Height = 2,
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(eve ? AuthorRankEveColor : AuthorRankStudyColor)
            };
            // The price rides on top of its own bar, so the bar and its dollars read as one.
            var stack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Bottom, Children = { price, block } };
            Grid.SetColumn(stack, index);
            chart.Children.Add(stack);
            var name = AuthorText(bar.Label, StyleSizes.Body, AuthorHeadingColor, selectable: false);
            // eve's name in the logo's face; the vendor named plainly for its model, with no mark or face standing in for its maker's brand.
            FrameworkElement named = name;
            if (eve)
                name.FontFamily = Controls.EveName.Font;
            else
                name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            named.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(named, 1);
            Grid.SetColumn(named, index);
            chart.Children.Add(named);
            var tokens = AuthorText(bar.TokensText, StyleSizes.Hint, AuthorDetailColor, selectable: false);
            tokens.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(tokens, 2);
            Grid.SetColumn(tokens, index);
            chart.Children.Add(tokens);
            scaled.Add((block, price, bar.Tokens / most));
        }
        // One line under every bar, so they read as standing on the same zero.
        var baseline = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(AuthorHeadingColor) };
        Grid.SetColumnSpan(baseline, bars.Count);
        chart.Children.Add(baseline);
        // The bars take whatever height the accuracy bars give the row, less the price over each, so the two charts stand the same height.
        chart.SizeChanged += (_, _) =>
        {
            double room = chart.RowDefinitions[0].ActualHeight;
            foreach (var (block, price, share) in scaled)
                block.Height = Math.Max(2, Math.Floor((room - price.ActualHeight - 3) * share));
        };
        if (hover.Length > 0)
            ToolTipService.SetToolTip(chart, hover);
        return chart;
    }

    // The criteria, each with its points and the judge's reason, then their average at the bottom with whether the answer matched and the judge's
    // cost.
    private static FrameworkElement RunReviewScore(RunAnswer answer)
    {
        // Partial Credit beside the verdict, so the page says what was missed as well as that it was.
        string said = RunReview.Verdict(answer.MemoryLabel, answer.BenchmarkPassed, answer.Composite, answer.Judgment);
        var verdict = RunReviewText(answer.Partial is { } partial ? $"{said} · {partial.Line}" : said);
        FrameworkElement note = verdict;
        if (answer.Criteria.Count == 0 || answer.Composite is not { } composite)
        {
            note.Margin = new Thickness(0, 4, 0, 0);
            return note;
        }
        // The criteria in a box of their own, as Packed Prompt is, its line the average and the verdict.
        var table = AuthorCriteriaTable(answer.Criteria, ("Average", ResponseJudge.ScoreText(composite), note));
        return RunReviewSection("Scores", $"Average {ResponseJudge.ScoreText(composite)} · {verdict.Text}", table);
    }

    // One of a run answer's boxes, Scores or Packed Prompt: blue, its line saying what is inside, pressed open to its content on white.
    private static FrameworkElement RunReviewSection(string title, string line, FrameworkElement content)
        => new Controls.ExpandingBox
        {
            Title = title,
            TitleSize = StyleSizes.Subheading,
            Reference = line.ReplaceLineEndings(" "),
            IsExpanded = false,
            Body = Controls.HeadedFrame.Create(null, content, Controls.FrameTone.Light),
            Margin = new Thickness(0, 4, 0, 0)
        };

    // One run deleted, its trial users' memories purged as an evaluation's are, then History drawn again without it.
    private async Task DeleteRunAsync(EvaluationCard card, AuthorRun run, string name)
    {
        if (_graphStore is null)
            return;
        if (!await ConfirmAuthorAsync($"Delete {name}?",
                "Its trials, scores and reports, and the memories its trial users built, are deleted, for good. The evaluation and its other runs stay.", "Delete"))
            return;
        try
        {
            foreach (var (description, command) in EvaluationDeletion.RunCommands(run.Run.RunId, run.Run.Trials.Select(trial => trial.TrialId).ToArray()))
            {
                HistoryStatusTextBlock.Text = $"Deleting {name}: {description}…";
                await _graphStore.ExecuteCommandAsync(command, CancellationToken.None).ConfigureAwait(true);
            }
            await PurgeUnkeptRunsAsync(line => HistoryStatusTextBlock.Text = line, maas.Purge.PurgeRecordedData.UserGroups).ConfigureAwait(true);
            _log.Info($"Deleted run {run.Run.RunId} of {card.Evaluation.Id}.");
        }
        catch (Exception exception)
        {
            HistoryStatusTextBlock.Text = $"{name} could not be deleted: " + DescribeReadFailure("Evaluation", exception);
        }
        _authorRuns.Remove(card.Evaluation.Id);
        await RefreshEvaluationCardAsync(card.Evaluation.Id);
        DrawHistoryPage();
    }

    // The blue box, its line the first line of the first turn that scored, pressed open to the selections in a frame that ends at the page's edge.
    private FrameworkElement RunPackedPrompt(string packedPrompt, string recallJson, string enrichError = "")
        => RunReviewSection("Packed Prompt", RunPackedPromptFirstLine(packedPrompt, recallJson, enrichError), RunFoldScroller(RunPackedPromptBody(packedPrompt, recallJson, enrichError)));

    // The first line the collapsed Packed Prompt shows: the closest chunk packed, else the first turn that scored, the Prompt or else the Response,
    // or why nothing was packed.
    private static string RunPackedPromptFirstLine(string packedPrompt, string recallJson, string enrichError)
    {
        if (enrichError.Length > 0)
            return "Enrich failed, nothing packed";
        var report = PackedPromptReport.Of(packedPrompt, recallJson);
        if (report.Memories.Count > 0)
            return $"{report.Memories.Count.ToString(CultureInfo.InvariantCulture)} {(report.Memories.Count == 1 ? "memory" : "memories")}: {report.Memories[0].Lines[^1]}";
        if (report.Chunks.Count > 0)
            return $"{LogDetail.Plural(report.Chunks.Count, "chunk")}: {report.Chunks[0].Chunk}";
        if (report.Selections.FirstOrDefault()?.Turn is not { } first)
            return "nothing packed";
        return first.You.Trim().Length > 0 ? first.You : first.Eve;
    }

    private static FrameworkElement RunPackedPromptBody(string packedPrompt, string recallJson, string enrichError = "")
    {
        var panel = new StackPanel { Spacing = 6 };
        if (enrichError.Length > 0)
        {
            var failed = RunReviewNamed("Enrich failed", enrichError, StyleSizes.Body);
            failed.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xB0, 0x24, 0x18));
            panel.Children.Add(failed);
        }
        // The turns alone: the date, the question and the instructions above them are the question's own heading or Copy All's, not a page to read.
        // What was packed and why, read by PackedPromptReport, the one reader enrich_prompt's output uses too, so the two never disagree.
        var report = PackedPromptReport.Of(packedPrompt, recallJson);
        // The Packed Prompt itself first, word for word as the answering model was sent it; the turns' boxes under it say why each was packed.
        if (packedPrompt.Trim().Length > 0)
        {
            panel.Children.Add(RunReviewBanner($"Sent to the model, {packedPrompt.Trim().Length.ToString("N0", CultureInfo.InvariantCulture)} characters"));
            panel.Children.Add(RunReviewText(packedPrompt.Trim()));
            panel.Children.Add(RunReviewBanner("Not sent to the model"));
        }
        var packed = new List<(double Score, FrameworkElement Box, TextBlock Place, string When, int? Memory)>();
        foreach (var selection in report.Selections)
        {
            var (when, you, eve) = (selection.Turn.When, selection.Turn.You, selection.Turn.Eve);
            var score = selection.Score;
            var marks = new FoundWordMarks(score?.Ranking is { } finding ? RunReview.FoundWordsOf(finding) : []);
            var said = new StackPanel { Spacing = 2 };
            // When it was said reads with who said it, not over the turn; the owner asked on 2026-12-05 for it to go after who
            // said it.
            said.Children.Add(RunReviewNamed($"{TranscriptLanes.Prompt} · {when}", you, StyleSizes.Hint, marks));
            if (eve.Length > 0)
                said.Children.Add(RunReviewNamed(TranscriptLanes.Response, eve, StyleSizes.Hint, marks));
            if (score?.PromptSummary is { Length: > 0 } speaker1Summary)
                said.Children.Add(RunReviewNamed(TranscriptLanes.PromptSummary, speaker1Summary, StyleSizes.Hint, marks));
            if (score?.ResponseSummary is { Length: > 0 } speaker2Summary)
                said.Children.Add(RunReviewNamed(TranscriptLanes.ResponseSummary, speaker2Summary, StyleSizes.Hint, marks));
            // Only the turn that scored is shown, its turns before left to the report: how a turn before came to be packed is recall's business.
            // One line until pressed, as a Turn Before is, so a Packed Prompt of five turns fits above the fold.
            var body = new StackPanel { Spacing = 0 };
            // What the prompt looked for and what in this turn it found, with the score and weight of each, so why the turn is here is read, not guessed.
            var shown = marks;
            if (score?.Ranking is { } matched)
            {
                body.Children.Add(Controls.PackedTurnBoxes.MatchTable(matched, Microsoft.UI.Colors.Black, picked => shown.Show(picked)));
            }
            // One line until pressed, so the pills and why the turn scored lead, and the Prompt and Response expand when wanted.
            var whole = Controls.PackedTurnBoxes.OneLineUntilPressed(RunPackedFirstLine(you, eve, $"{TranscriptLanes.Prompt} · {when}"), said);
            whole.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(whole);
            // "Memory 1", its place in the Packed Prompt, set once the turns are in order, and its score at the right of the heading, where it stands out.
            var heading = new Grid { ColumnSpacing = 14 };
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var place = AuthorText(string.Empty, StyleSizes.Body, Microsoft.UI.Colors.White, selectable: false);
            heading.Children.Add(place);
            double similarity = selection.Ranked ?? double.MinValue;
            string scoreText = similarity == double.MinValue ? string.Empty : similarity.ToString("0.0000", CultureInfo.InvariantCulture);
            string scoreLine = scoreText.Length > 0 ? $"score: {scoreText}" : score?.BadgeText ?? string.Empty;
            if (scoreLine.Length > 0)
            {
                var scored = AuthorText(scoreLine, StyleSizes.Body, Microsoft.UI.Colors.White, selectable: false);
                scored.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                Grid.SetColumn(scored, 1);
                heading.Children.Add(scored);
            }
            var box = Controls.PackedTurnBoxes.Packed(heading, body);
            packed.Add((similarity, box, place, when, selection.ListScore is null ? null : selection.Place));
        }
        // The best-scoring turn first, each with its lead-ins.
        var cut = report.NotPacked;
        // Highest score first, as the recall list packed them.
        var ranked = packed.OrderByDescending(turn => turn.Score).ToArray();
        for (int index = 0; index < ranked.Length; index++)
        {
            var place = ranked[index].Place;
            int memory = ranked[index].Memory ?? index + 1;
            place.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"Memory {memory.ToString(CultureInfo.InvariantCulture)}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            panel.Children.Add(ranked[index].Box);
        }
        // The closest turns left out, each on one line with how it ranked, so a turn that should have been packed shows why it was not.
        if (cut.Count > 0)
        {
            var notPacked = new StackPanel { Spacing = 4 };
            foreach (var (turn, ranking) in cut)
            {
                var said = new StackPanel { Spacing = 2 };
                said.Children.Add(RunReviewNamed(TranscriptLanes.Prompt, turn.Prompt, StyleSizes.Hint));
                if (turn.Response.Length > 0)
                    said.Children.Add(RunReviewNamed(TranscriptLanes.Response, turn.Response, StyleSizes.Hint));
                var heading = new Grid { ColumnSpacing = 14 };
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var date = AuthorText(turn.DateTime, StyleSizes.Hint, AuthorDetailColor, selectable: false);
                heading.Children.Add(date);
                if (ranking is not null)
                {
                    var line = Controls.PackedTurnBoxes.RankingLine(ranking, AuthorDetailColor, Windows.UI.Color.FromArgb(0xFF, 0x9A, 0xA6, 0xB2));
                    Grid.SetColumn(line, 1);
                    heading.Children.Add(line);
                }
                notPacked.Children.Add(Controls.PackedTurnBoxes.TurnBefore(Controls.PackedTurnBoxes.OneLineUntilPressed(heading, new StackPanel { Spacing = 2, Children = { RunPackedFirstLine(turn.Prompt, turn.Response), said } })));
            }
            panel.Children.Add(new Controls.ExpandingBox
            {
                Title = "Not Packed",
                Reference = cut.Count == 1 ? "1 turn, closest first" : $"{cut.Count.ToString(CultureInfo.InvariantCulture)} turns, closest first",
                IsExpanded = false,
                Body = notPacked,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        return panel;
    }

    // A line that says which side of the boundary what follows is on: sent to the model, or only shown here.
    private static TextBlock RunReviewBanner(string text)
    {
        var banner = RunReviewText(text);
        banner.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        banner.Margin = new Thickness(0, 6, 0, 0);
        return banner;
    }

    // A packed turn's first line, "Prompt (Maria): what's the deal with that note?", until pressed.
    private static TextBlock RunPackedFirstLine(string you, string eve, string who = "")
    {
        var line = new TextBlock { FontSize = StyleSizes.Hint, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        bool user = you.Trim().Length > 0;
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = (who.Length > 0 ? who : user ? TranscriptLanes.Prompt : TranscriptLanes.Response) + ": ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = (user ? you : eve).ReplaceLineEndings(" ") });
        return line;
    }

    private static TextBlock RunReviewNamed(string name, string text, double size, FoundWordMarks? marks = null)
    {
        var block = RunReviewText(string.Empty);
        block.FontSize = size;
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = name + ": ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        // The text's own **bold** drawn bold, its marks dropped, as Conversation draws it; each word recall found in the turn is highlighted.
        var segments = MarkdownBold.Split(text);
        // A word a pill found reads at the body size and the rest a size smaller, so the words that chose the turn stand out of it; a turn's own
        // bold is dropped where pills mark it, since it draws the eye to what scored nothing.
        foreach (var segment in segments)
        {
            var weight = segment.Marked && marks is null ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
            int at = 0;
            foreach (var (start, length) in marks is null ? [] : RunReview.FoundWords(segment.Text, marks.Found))
            {
                if (start > at)
                    block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = segment.Text[at..start], FontWeight = weight });
                block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = segment.Text.Substring(start, length), FontWeight = weight, FontSize = StyleSizes.Body });
                at = start + length;
            }
            if (at < segment.Text.Length)
                block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = segment.Text[at..], FontWeight = weight });
        }
        marks?.Add(block, name.Length + 2, string.Concat(segments.Select(segment => segment.Text)));
        return block;
    }

    // The found words highlighted across a packed turn and its turns before: every one until some are picked, then only those.
    private sealed class FoundWordMarks(IReadOnlyCollection<string> found)
    {
        public IReadOnlyCollection<string> Found => found;

        private readonly List<(TextBlock Block, int Offset, string Text)> _blocks = [];

        public void Add(TextBlock block, int offset, string text)
        {
            _blocks.Add((block, offset, text));
            Mark(block, offset, text, found);
        }

        public void Show(IReadOnlyCollection<string> picked)
        {
            foreach (var (block, offset, text) in _blocks)
                Mark(block, offset, text, RunReview.MarkedWords(found, picked));
        }

        // A new highlighter each time, since one already drawn does not redraw when its ranges change.
        private static void Mark(TextBlock block, int offset, string text, IReadOnlyCollection<string> words)
        {
            block.TextHighlighters.Clear();
            var highlighter = new Microsoft.UI.Xaml.Documents.TextHighlighter { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xE0, 0x82)) };
            foreach (var (start, length) in RunReview.FoundWords(text, words))
                highlighter.Ranges.Add(new Microsoft.UI.Xaml.Documents.TextRange { StartIndex = offset + start, Length = length });
            if (highlighter.Ranges.Count > 0)
                block.TextHighlighters.Add(highlighter);
        }
    }

    // A standard button naming the page it opens, so the box's own text stays selectable to copy.
    private static Button RunReviewOpen(string word, string tip, Action pressed)
    {
        var button = StandardButtons.Onward(word, tip);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.Click += (_, _) => pressed();
        return button;
    }

    // Text in a review box, selectable to copy, since the chevron and not the box opens the next page.
    private static TextBlock RunReviewText(string text)
    {
        var block = AuthorText(text, StyleSizes.Body, AuthorHeadingColor);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }
}
