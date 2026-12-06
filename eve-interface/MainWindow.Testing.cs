using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;
using eve.Providers;
using eve.Deploy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace eve;

// The Evaluations tab: one card per evaluation, the editor as a popup over them, showing only what a comparison needs; Run and Compare are in MainWindow.Trials.cs.
// The JSON, the rules, the review and the table text are in eve.Data; this file is presentation and wiring.
public sealed partial class MainWindow
{
    private readonly ObservableCollection<EvaluationCard> _evaluations = new();
    private readonly ObservableCollection<TrialStepRow> _evaluationSteps = new();

    // The evaluation as last read from Evaluations, whose version and save stamp the editor keeps; null while the editor holds an evaluation not yet saved.
    private Evaluation? _storedEvaluation;

    // The evaluation as shown, which carries the fields the editor no longer draws (id, description, category, caps, source) into the next save unchanged.
    private Evaluation _shownEvaluation = new();
    private bool _testingControlsReady;
    private bool _evaluationsLoading;

    // Judge is built for benchmark questions and never written by a person.
    private static readonly EvaluationStepKind[] StepKinds = Enum.GetValues<EvaluationStepKind>().Where(kind => kind != EvaluationStepKind.Judge).ToArray();

    private void PrepareEvaluationsControls()
    {
        if (_testingControlsReady)
            return;

        EvaluationsListView.ItemsSource = _evaluations;
        EvaluationStepItems.ItemsSource = _evaluationSteps;
        EvaluationStepKindComboBox.ItemsSource = StepKinds.Select(EvaluationWords.StepKind).ToList();
        EvaluationStepKindComboBox.SelectedIndex = 0;

        _testingControlsReady = true;
        ShowEvaluation(NewEvaluation(), stored: null);
    }

    private async void EvaluationsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(AppTab.Evaluations);
                PrepareEvaluationsControls();
            },
            () => RunFooterActivityAsync("Evaluation", "Reading evaluations", () => RefreshEvaluationsAsync()));
    }

    private async void RefreshEvaluationsButton_Click(object sender, RoutedEventArgs e)
        => await RunFooterActivityAsync("Evaluation", "Reading evaluations", () => RefreshEvaluationsAsync());

    private async Task RefreshEvaluationsAsync(string? selectId = null)
    {
        string? waitLine = PageWaitLine("Evaluations", _graphStore is not null, () => RefreshEvaluationsAsync(),
            "Evaluations are not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _graphStore is null)
        {
            SetFooterPageLine(AppTab.Evaluations, statusLine);
            return;
        }

        if (_evaluationsLoading)
            return;

        _evaluationsLoading = true;
        RefreshEvaluationsButton.IsEnabled = false;
        SetFooterPageLine(AppTab.Evaluations, string.Empty);

        try
        {
            string body = await _graphStore.QueryAsync(EvaluationTable.LatestQuery, CancellationToken.None).ConfigureAwait(true);
            var rows = KustoTable.Read(body);
            var (cases, unreadable) = EvaluationTable.Read(rows);
            _evaluationCreatedAt = EvaluationTable.ReadCreated(rows);

            // The cards draw at once and fill in their trials as each evaluation's are read, so a slow read never leaves the screen blank.
            _evaluations.Clear();
            foreach (var evaluation in cases)
                _evaluations.Add(new EvaluationCard(evaluation, EvaluationCard.Reading));
            FillEvaluationSelector();
            SelectAuthorEvaluation();

            string unreadableLine = unreadable.Count == 0 ? string.Empty : $" {LogDetail.Plural(unreadable.Count, "row")} could not be read: {string.Join("; ", unreadable)}";
            // Only what needs reading: the count of evaluations was not worth the line.
            SetFooterPageLine(AppTab.Evaluations, unreadableLine.Trim());

            // A save re-reads the evaluations, and the editor goes on showing the version the table now holds.
            if (selectId is not null && EvaluationEditorPopup.Visibility == Visibility.Visible && cases.FirstOrDefault(evaluation => evaluation.Id == selectId) is { } saved)
                ShowEvaluation(saved, stored: saved);

            await ReadContestedQuestionsAsync().ConfigureAwait(true);
            foreach (var evaluation in cases)
                await RefreshEvaluationCardAsync(evaluation.Id).ConfigureAwait(true);

            // A run left running with nothing behind it, as one cut off by a lost connection, is marked failed here rather than on the next Re-Run.
            if (await ClearStuckTrialsAsync().ConfigureAwait(true) > 0)
            {
                _authorRuns.Clear();
                foreach (var evaluation in cases)
                    await RefreshEvaluationCardAsync(evaluation.Id).ConfigureAwait(true);
                DrawAuthorDetail(null);
            }
        }
        catch (Exception ex)
        {
            string? reason = ReadFailureLine("Evaluation", ex, () => RefreshEvaluationsAsync());
            SetFooterPageLine(AppTab.Evaluations, reason is null ? string.Empty : "Unable to load evaluations from Data Explorer. " + reason);
            if (reason is not null)
                ReportFooterActivityFailure("Unable to load evaluations from Data Explorer. " + reason);
        }
        finally
        {
            _evaluationsLoading = false;
            RefreshEvaluationsButton.IsEnabled = true;
        }
    }

    // The benchmark's contested questions, read with the evaluations, so Worst Response never picks one; a failed read leaves the last set.
    private IReadOnlySet<string> _contestedQuestionIds = new HashSet<string>(StringComparer.Ordinal);

    private async Task ReadContestedQuestionsAsync()
    {
        try
        {
            _contestedQuestionIds = ContestedQuestionsTable.ReadIds(KustoTable.Read(
                await _graphStore!.QueryAsync(ContestedQuestionsTable.ContestedIdsQuery(), CancellationToken.None).ConfigureAwait(true)));
        }
        catch (Exception exception)
        {
            _log.Warn($"The contested questions could not be read: {DescribeReadFailure("Evaluation", exception, log: false)}");
        }
    }

    // Reads one evaluation's latestTrials and their steps and redraws its card; a read that fails says so on the card rather than leaving it reading.
    private async Task RefreshEvaluationCardAsync(string evaluationId)
    {
        int index = IndexOfEvaluationCard(evaluationId);
        if (index < 0 || _graphStore is null)
            return;

        var evaluation = _evaluations[index].Evaluation;
        EvaluationCardSummary summary;

        try
        {
            string runsBody = await _graphStore.QueryAsync(TrialTable.TrialsForEvaluationQuery(evaluationId, EvaluationCard.TrialsRead), CancellationToken.None).ConfigureAwait(true);
            var trials = TrialTable.ReadTrials(KustoTable.Read(runsBody));
            string stepsBody = await _graphStore.QueryAsync(TrialTable.StepsForTrialsQuery(trials.Select(trial => trial.TrialId)), CancellationToken.None).ConfigureAwait(true);
            var steps = TrialTable.ReadSteps(KustoTable.Read(stepsBody));
            summary = TrialLines.CardSummary(evaluation, trials, steps, FormatTrialTime, DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            summary = EvaluationCard.Unread("Trials could not be read: " + DescribeReadFailure("Evaluation", exception));
        }

        // The list may have been redrawn while this read ran, so the card is found again by id.
        index = IndexOfEvaluationCard(evaluationId);
        if (index >= 0)
        {
            _evaluations[index] = new EvaluationCard(_evaluations[index].Evaluation, summary);
            DrawAuthorDetail(_evaluations[index]);
        }
    }

    private int IndexOfEvaluationCard(string evaluationId)
    {
        for (int index = 0; index < _evaluations.Count; index++)
        {
            if (string.Equals(_evaluations[index].Evaluation.Id, evaluationId, StringComparison.Ordinal))
                return index;
        }

        return -1;
    }

    // New opens the same editor Edit does, empty: a source draws its questions on Save, and no source leaves the steps to write.
    private async void NewEvaluationButton_Click(object sender, RoutedEventArgs e)
    {
        PrepareEvaluationsControls();
        await ReadQuestionSetVersionsForEditorAsync().ConfigureAwait(true);
        await ReadLoadedSetsForEditorAsync().ConfigureAwait(true);
        ShowEvaluation(NewEvaluation(), stored: null);
        OpenEvaluationEditor("New Evaluation");
    }

    private void OpenEvaluationEditor(string title)
    {
        EvaluationEditorTitleTextBlock.Text = title;
        ShowEvaluationEditor(true);
    }

    // While the editor is open the side bar is off, so nothing navigates out from under an unsaved evaluation.
    private void ShowEvaluationEditor(bool open)
    {
        EvaluationEditorPopup.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SideBar.IsHitTestVisible = !open;
    }

    private void CloseEvaluationEditorButton_Click(object sender, RoutedEventArgs e)
        => ShowEvaluationEditor(false);

    // Source is left blank: it says where the evaluation came from, which the signed-in name does not; SavedBy records who saved it.
    private Evaluation NewEvaluation() => new()
    {
        Id = Evaluation.NewId(),
        Model = DeployManifest.Catalog().DefaultFamily,
        Runs = Evaluation.DefaultPasses,
        Steps = [new EvaluationStep { Kind = EvaluationStepKind.Prompt }],
        Trials = Evaluation.DefaultTrials
    };

    private string SignedInAuthor() => _authService.FoundrySignedInUser ?? Environment.UserName;

    private void ShowEvaluation(Evaluation evaluation, Evaluation? stored)
    {
        _storedEvaluation = stored;
        _shownEvaluation = evaluation;

        EvaluationNameTextBox.Text = evaluation.Name;
        ShowEvaluationSource(evaluation);
        EvaluationPassesTextBox.Text = evaluation.Runs.ToString(CultureInfo.InvariantCulture);
        // A new evaluation starts at the default pause; a saved one shows its own, none as 0.
        EvaluationPauseTextBox.Text = (evaluation.Benchmark is { } pausing ? pausing.PauseSeconds ?? 0 : LongMemEvalEvaluation.DefaultPauseSeconds).ToString(CultureInfo.InvariantCulture);
        EvaluationThreadedCheckBox.IsChecked = ThreadModes.IsThreaded(evaluation.Thread);
        EvaluationRecallSimilaritySlider.Text = evaluation.RecallSimilarity is { } similarity ? similarity.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;
        EvaluationRecallPackedTurnsTextBox.Text = evaluation.RecallPackedTurns is { } packed ? packed.ToString(CultureInfo.InvariantCulture) : string.Empty;
        EvaluationRecallEveWeightTextBox.Text = evaluation.RecallEveWeight is { } weight ? weight.ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;
        EvaluationRecallTurnsBeforeTextBox.Text = evaluation.RecallTurnsBefore is { } before ? before.ToString(CultureInfo.InvariantCulture) : string.Empty;

        // A family the catalog has since dropped stays visible and selected, so validation can say so rather than the box quietly moving.
        var families = DeployManifest.Catalog().Families.ToList();
        if (evaluation.Model.Length > 0 && !families.Contains(evaluation.Model, StringComparer.OrdinalIgnoreCase))
            families.Add(evaluation.Model);
        EvaluationModelComboBox.ItemsSource = families;
        EvaluationModelComboBox.SelectedItem = families.FirstOrDefault(family => string.Equals(family, evaluation.Model, StringComparison.OrdinalIgnoreCase));
        // The judge starts at the evaluation's own, or for one that names none the Judge seat on Configure, Models, moved off the answering family.
        var catalog = DeployManifest.Catalog();
        string judge = evaluation.JudgeModel is { Length: > 0 } own ? own
            : ResponseJudge.IndependentFamily(catalog.FamilyOf(JudgeModelForTrial(catalog)) ?? ResponseJudge.DefaultFamily, evaluation.Model, catalog.Families);
        var judges = catalog.Families.ToList();
        if (!judges.Contains(judge, StringComparer.OrdinalIgnoreCase))
            judges.Add(judge);
        EvaluationJudgeModelComboBox.ItemsSource = judges;
        EvaluationJudgeModelComboBox.SelectedItem = judges.FirstOrDefault(family => string.Equals(family, judge, StringComparison.OrdinalIgnoreCase));

        _evaluationSteps.Clear();
        foreach (var step in evaluation.Steps)
            _evaluationSteps.Add(new TrialStepRow(step));
        RenumberTrialSteps();

        EvaluationVersionTextBlock.Text = stored is null
            ? "unsaved"
            : $"version {stored.Version} · saved {DisplayClock.Format(stored.SavedAt, "yyyy-MM-dd HH:mm")} by {stored.SavedBy}";
        ShowEvaluationProblems([]);
    }

    // What the editor holds now, with a sentence for each box that does not read as its type.
    private Evaluation EditedEvaluation(List<string> problems)
    {
        int trials = 1;
        if (!int.TryParse(EvaluationPassesTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out trials))
        {
            problems.Add($"Passes \"{EvaluationPassesTextBox.Text}\" is not a whole number.");
            trials = 1;
        }


        if (RecallOverrides.ReadSimilarity(EvaluationRecallSimilaritySlider.Text, out double? recallSimilarity) is { } similarityProblem)
            problems.Add(similarityProblem);
        if (RecallOverrides.ReadPackedTurns(EvaluationRecallPackedTurnsTextBox.Text, out int? recallPackedTurns) is { } packedProblem)
            problems.Add(packedProblem);
        if (RecallOverrides.ReadEveWeight(EvaluationRecallEveWeightTextBox.Text, out double? recallEveWeight) is { } weightProblem)
            problems.Add(weightProblem);
        if (RecallOverrides.ReadTurnsBefore(EvaluationRecallTurnsBeforeTextBox.Text, out int? recallTurnsBefore) is { } beforeProblem)
            problems.Add(beforeProblem);

        var steps = new List<EvaluationStep>();
        foreach (var row in _evaluationSteps)
            steps.Add(row.ToStep(problems));

        return new Evaluation
        {
            Id = _shownEvaluation.Id,
            Version = _storedEvaluation?.Version ?? 0,
            Name = EvaluationNameTextBox.Text,
            Description = _shownEvaluation.Description,
            Category = _shownEvaluation.Category,
            Model = EvaluationModelComboBox.SelectedItem as string ?? string.Empty,
            JudgeModel = EvaluationJudgeModelComboBox.SelectedItem as string,
            // An evaluation names no memory type: Run plays every trial. eve-documentation/DECISIONS.md#decision-an-evaluation-records-its-trials
            MemoryType = null,
            Runs = trials,
            CostCapUsd = _shownEvaluation.CostCapUsd,
            TimeCapMinutes = _shownEvaluation.TimeCapMinutes,
            Source = _shownEvaluation.Source,
            SavedAt = _storedEvaluation?.SavedAt ?? default,
            SavedBy = _storedEvaluation?.SavedBy ?? string.Empty,
            Steps = steps,
            Thread = EvaluationThreadedCheckBox.IsChecked == true ? ThreadModes.Threaded : null,
            RecallSimilarity = recallSimilarity,
            RecallPackedTurns = recallPackedTurns,
            RecallEveWeight = recallEveWeight,
            RecallTurnsBefore = recallTurnsBefore,
            Benchmark = _shownEvaluation.Benchmark,
            Trials = ChosenEditorTrials(problems)
        };
    }

    // A changed source, size or question set draws the questions first, so what is checked and appended is what will be played.
    private async void SaveEvaluationButton_Click(object sender, RoutedEventArgs e)
    {
        var problems = new List<string>();
        var edited = EditedEvaluation(problems);
        int? pause = EditorPauseSeconds(problems);
        // With a source the questions come from the benchmark, so the steps are dropped; without one the benchmark is.
        edited = ChosenEditorSource() is null ? edited with { Benchmark = null } : edited with { Steps = [] };

        if (_graphStore is null)
        {
            SetFooterPageLine(AppTab.Evaluations, "Data Explorer is not configured, so nothing can be appended.");
            return;
        }

        SaveEvaluationButton.IsEnabled = false;

        try
        {
            if (problems.Count == 0 && ChosenEditorSource() is { } flavor && EditorSourceChanged())
            {
                var size = ChosenEditorSize() ?? LongMemEvalSize.SmokeTest;
                SetFooterPageLine(AppTab.Evaluations, $"Drawing {LongMemEvalSizes.Label(size)} from LongMemEval {flavor.Name}…");
                if (await DrawBenchmarkAsync(flavor, size, ChosenEditorQuestionSet(), edited).ConfigureAwait(true) is not { } drawn)
                    return;
                edited = drawn;
            }
            if (edited.Benchmark is { } drawnBenchmark)
                edited = edited with { Benchmark = drawnBenchmark with { PauseSeconds = pause, IncludeContested = EditorIncludesContested() ? true : null } };

            problems.AddRange(EvaluationValidation.Problems(edited, DeployManifest.Catalog().Families.ToArray()));
            ShowEvaluationProblems(problems);
            if (problems.Count > 0)
                return;

            await AppendEvaluationVersionAsync(edited).ConfigureAwait(true);
            ShowEvaluationEditor(false);
            // What was just saved is what the owner wants to see, so it is chosen and opens, wherever it sits in the
            // list.
            if (_evaluations.Any(card => card.Evaluation.Id == edited.Id))
                ChooseEvaluation(edited.Id);
            SetFooterPageLine(AppTab.Evaluations, $"Saved version {_lastSavedVersion} of \"{EvaluationJson.Tidy(edited).Name}\".");
        }
        catch (Exception exception)
        {
            SetFooterPageLine(AppTab.Evaluations, $"The evaluation could not be saved: {DescribeReadFailure("Evaluation", exception)}");
        }
        finally
        {
            SaveEvaluationButton.IsEnabled = true;
        }
    }

    private int _lastSavedVersion;

    // Every change is a new row one version up: a save from the editor, a trial taken off, and a delete. The cards are then read again.
    private async Task AppendEvaluationVersionAsync(Evaluation evaluation)
    {
        string highest = await _graphStore!.QueryAsync(EvaluationTable.HighestVersionQuery(evaluation.Id.Trim()), CancellationToken.None).ConfigureAwait(true);
        var saving = evaluation with
        {
            Version = EvaluationTable.ReadHighestVersion(KustoTable.Read(highest)) + 1,
            SavedAt = DateTimeOffset.UtcNow,
            SavedBy = SignedInAuthor()
        };

        await _graphStore.ExecuteCommandAsync(EvaluationTable.AppendCommand(saving), CancellationToken.None).ConfigureAwait(true);
        _lastSavedVersion = saving.Version;
        await RefreshEvaluationsAsync(selectId: EvaluationJson.Tidy(saving).Id).ConfigureAwait(true);
    }

    // The edited evaluation with its questions drawn from LongMemEval at the chosen size: one question at random, a frozen question set, or every question.
    // Named for the source, size and hour unless a name was typed; null, with the reason on the status line, when nothing could be drawn.
    // eve-documentation/DECISIONS.md#decision-evaluations-are-data-made-in-the-app
    private async Task<Evaluation?> DrawBenchmarkAsync(LongMemEvalFlavor flavor, LongMemEvalSize size, (int Set, string Version) set, Evaluation edited)
    {
        string query;
        // Only staged questions are drawn, so a set part-staged gives fewer than asked for, and the evaluation says so and asks those.
        int asked = 1;
        switch (size)
        {
            case LongMemEvalSize.ABTest:
                var keys = LongMemEvalPublication.ReadQuestionKeys(KustoTable.Read(await _graphStore!.QueryAsync(LongMemEvalPublication.QuestionKeysQuery(flavor.Id), CancellationToken.None).ConfigureAwait(true)));
                var ids = LongMemEvalQuestionSets.IdsOf(set.Set, LongMemEvalQuestionSets.Assign(keys, set.Version));
                if (ids.Count == 0)
                {
                    SetFooterPageLine(AppTab.Evaluations, $"{flavor.Title} holds no questions to deal into sets. Import it on Data, Benchmarks.");
                    return null;
                }
                query = LongMemEvalPublication.QuestionsByIdQuery(flavor.Id, ids, readyOnly: true);
                asked = ids.Count;
                break;
            case LongMemEvalSize.Full:
                query = LongMemEvalPublication.QuestionsQuery(flavor.Id, null, readyOnly: true);
                asked = (int)eve.Import.ImportLongMemEval.Count(await _graphStore!.QueryAsync(StagedBenchmarkTurns.QuestionCountQuery(flavor.Id), CancellationToken.None).ConfigureAwait(true));
                break;
            case LongMemEvalSize.NamedQuestion:
                string namedId = EvaluationQuestionIdTextBox.Text.Trim();
                if (namedId.Length == 0)
                {
                    SetFooterPageLine(AppTab.Evaluations, "Type the question's id, such as gpt4_e414231f, to ask that one question.");
                    return null;
                }
                query = LongMemEvalPublication.QuestionsByIdQuery(flavor.Id, [namedId], readyOnly: true);
                break;
            case LongMemEvalSize.MegaSmokeTest:
                query = LongMemEvalPublication.RandomQuestionsQuery(flavor.Id, LongMemEvalSizes.MegaSmokeTestQuestions, includeContested: EditorIncludesContested(), readyOnly: true);
                asked = LongMemEvalSizes.MegaSmokeTestQuestions;
                break;
            default:
                // Each evaluation draws its own question; every run, pass and trial of it then asks that same one.
                query = LongMemEvalPublication.RandomQuestionsQuery(flavor.Id, LongMemEvalEvaluation.DefaultQuestionCount, includeContested: EditorIncludesContested(), readyOnly: true);
                break;
        }

        var rows = KustoTable.Read(await _graphStore!.QueryAsync(query, CancellationToken.None).ConfigureAwait(true));
        var drawnAt = DateTimeOffset.UtcNow;
        var drawn = LongMemEvalEvaluation.From(flavor, LongMemEvalPublication.ReadQuestions(rows), rows.Select(row => row.Text("Revision") ?? string.Empty).FirstOrDefault() ?? string.Empty,
            edited.Id, edited.Model, SignedInAuthor(), drawnAt);
        if (drawn is null)
        {
            SetFooterPageLine(AppTab.Evaluations, size == LongMemEvalSize.NamedQuestion
                ? $"{flavor.Title} has no ready question {EvaluationQuestionIdTextBox.Text.Trim()}; check the id, or Stage the set on Measure, Benchmarks."
                : $"{flavor.Title} has no ready questions to draw. Stage it on Measure, Benchmarks.");
            return null;
        }

        var named = LongMemEvalSizes.Named(drawn, flavor, size, set.Set, drawnAt, set.Version);
        int ready = named.Benchmark!.QuestionIds.Count;
        if (ready < asked)
        {
            string fewer = LongMemEvalSizes.FewerReady(ready, asked);
            named = named with { Description = $"{named.Description} {fewer}" };
            SetFooterPageLine(AppTab.Evaluations, $"{fewer} Stage {flavor.Title} on Measure, Benchmarks for the rest.");
        }
        bool typed = edited.Name.Trim().Length > 0 && edited.Name != _storedEvaluation?.Name;
        _log.Info($"Drew {LogDetail.Plural(named.Benchmark!.QuestionIds.Count, "question")} for {edited.Id}: {string.Join(", ", named.Benchmark.QuestionIds)}.");
        return edited with
        {
            Name = typed ? edited.Name : named.Name,
            Description = named.Description,
            Benchmark = named.Benchmark,
            Steps = []
        };
    }

    // The editor's source row and trials, from the evaluation shown: a drawn evaluation shows how it was drawn, and an older one with no size keeps its questions.
    private void ShowEvaluationSource(Evaluation evaluation)
    {
        // Only loaded sets can be chosen, a set not loaded drawn as a ghost; an evaluation's own set shows even when it is one.
        FillLoadedSets(EvaluationSourceComboBox, _loadedSets, noneChoice: "No source", choose: evaluation.Benchmark?.Flavor);
        if (evaluation.Benchmark is null)
            EvaluationSourceComboBox.SelectedIndex = 0;
        EvaluationIncludeContestedCheckBox.IsChecked = evaluation.Benchmark?.IncludeContested == true;
        EvaluationSizeComboBox.ItemsSource = LongMemEvalSizes.All.Select(LongMemEvalSizes.Label).ToList();
        EvaluationSizeComboBox.SelectedIndex = evaluation.Benchmark is null
            ? 0
            : evaluation.Benchmark.Size is { } size ? LongMemEvalSizes.All.ToList().IndexOf(size) : -1;
        // Every saved version's ten sets, newest version first; an evaluation drawn from an older one shows that one.
        _editorQuestionSets = _questionSetVersions.SelectMany(version => Enumerable.Range(1, LongMemEvalQuestionSets.Count).Select(number => (number, version))).ToArray();
        EvaluationQuestionSetComboBox.ItemsSource = _editorQuestionSets.Select(choice => $"Set {choice.Set} {choice.Version}").ToList();
        int setIndex = evaluation.Benchmark is { QuestionSet: { } drawnSet } drawnBenchmark
            ? Array.IndexOf(_editorQuestionSets, (drawnSet, drawnBenchmark.QuestionSetVersion ?? LongMemEvalQuestionSets.Version))
            : -1;
        EvaluationQuestionSetComboBox.SelectedIndex = Math.Max(0, setIndex);
        EvaluationQuestionIdTextBox.Text = evaluation.Benchmark is { Size: LongMemEvalSize.NamedQuestion } namedFrom ? namedFrom.QuestionIds.FirstOrDefault() ?? string.Empty : string.Empty;

        EvaluationTrialsPanel.Children.Clear();
        foreach (var memory in TrialRequests.MemoryParameters)
            EvaluationTrialsPanel.Children.Add(new CheckBox { Content = EvaluationWords.MemoryShortName(memory), IsChecked = evaluation.PlayedTrials.Contains(memory), Tag = memory, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black), Style = (Style)Application.Current.Resources["FieldCheckBoxStyle"] });

        EvaluationQuestionsTextBlock.Text = evaluation.Benchmark is { } drawnFrom
            ? $"{drawnFrom.QuestionIds.Count} question{(drawnFrom.QuestionIds.Count == 1 ? string.Empty : "s")} from {drawnFrom.Name} {drawnFrom.Flavor}; a changed source, size or question set draws them afresh on Save."
            : string.Empty;
        ShowEvaluationSourceFields();
    }

    private void EvaluationSourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowEvaluationSourceFields();

    // Size and question set only mean something once there is a source, and the steps only without one.
    private void ShowEvaluationSourceFields()
    {
        bool sourced = ChosenEditorSource() is not null;
        var visibleWithSource = sourced ? Visibility.Visible : Visibility.Collapsed;
        EvaluationSizeLabel.Visibility = EvaluationSizePanel.Visibility = visibleWithSource;
        EvaluationPauseLabel.Visibility = EvaluationPausePanel.Visibility = visibleWithSource;
        bool abTest = sourced && ChosenEditorSize() == LongMemEvalSize.ABTest;
        EvaluationQuestionSetLabel.Visibility = EvaluationQuestionSetPanel.Visibility = abTest ? Visibility.Visible : Visibility.Collapsed;
        bool namedQuestion = sourced && ChosenEditorSize() == LongMemEvalSize.NamedQuestion;
        EvaluationQuestionIdLabel.Visibility = EvaluationQuestionIdPanel.Visibility = namedQuestion ? Visibility.Visible : Visibility.Collapsed;
        EvaluationQuestionsTextBlock.Visibility = sourced && EvaluationQuestionsTextBlock.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EvaluationStepsPanel.Visibility = sourced ? Visibility.Collapsed : Visibility.Visible;
    }

    // The pause typed, in whole seconds from 0 to a day; 0 is saved as none.
    private int? EditorPauseSeconds(List<string> problems)
    {
        if (!int.TryParse(EvaluationPauseTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) || seconds is < 0 or > 86400)
        {
            problems.Add($"Pause \"{EvaluationPauseTextBox.Text}\" is not a whole number of seconds from 0 to 86400.");
            return null;
        }
        return seconds > 0 ? seconds : null;
    }

    private LongMemEvalFlavor? ChosenEditorSource() => ChosenSet(EvaluationSourceComboBox);

    private bool EditorIncludesContested() => EvaluationIncludeContestedCheckBox.IsChecked == true;

    // Null is no size chosen, which keeps the questions an older evaluation was drawn with.
    private LongMemEvalSize? ChosenEditorSize()
        => EvaluationSizeComboBox.SelectedIndex >= 0 ? LongMemEvalSizes.All[EvaluationSizeComboBox.SelectedIndex] : null;

    private (int Set, string Version)[] _editorQuestionSets = [];

    private (int Set, string Version) ChosenEditorQuestionSet()
        => _editorQuestionSets.Length == 0 ? (1, LongMemEvalQuestionSets.Version) : _editorQuestionSets[Math.Clamp(EvaluationQuestionSetComboBox.SelectedIndex, 0, _editorQuestionSets.Length - 1)];

    // A new evaluation with a source always draws; a saved one draws again only when its source, size or question set changed.
    private bool EditorSourceChanged()
    {
        if (ChosenEditorSource() is not { } flavor)
            return false;
        if (_shownEvaluation.Benchmark is not { } benchmark || benchmark.Flavor != flavor.Id)
            return true;
        if (ChosenEditorSize() is not { } size)
            return false;
        var chosen = ChosenEditorQuestionSet();
        return benchmark.Size != size || (size == LongMemEvalSize.ABTest
            && (benchmark.QuestionSet != chosen.Set || (benchmark.QuestionSetVersion ?? LongMemEvalQuestionSets.Version) != chosen.Version))
            || (size == LongMemEvalSize.NamedQuestion && !benchmark.QuestionIds.Contains(EvaluationQuestionIdTextBox.Text.Trim(), StringComparer.Ordinal));
    }

    private IReadOnlyList<MemoryParameter> ChosenEditorTrials(List<string> problems)
    {
        var chosen = EvaluationTrialsPanel.Children.OfType<CheckBox>().Where(box => box.IsChecked == true).Select(box => (MemoryParameter)box.Tag).ToArray();
        if (chosen.Length == 0)
            problems.Add("Tick at least one trial, or there is nothing to run.");
        return EvaluationTrials.Ordered(chosen);
    }

    // The editor's evaluation as it stands, saved or not, editable; Apply loads it unsaved, so Save appends the next version of its id or version 1 of a new one.
    // The dialog stays open on a problem, so the text can be fixed where it is.
    private async void EvaluationRawJsonButton_Click(object sender, RoutedEventArgs e)
    {
        PrepareEvaluationsControls();

        var editorProblems = new List<string>();
        var shown = EditedEvaluation(editorProblems);

        // AcceptsReturn before Text, because a TextBox given its text while single-line keeps only the first line.
        var jsonTextBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = false,
            FontFamily = new FontFamily("Consolas"),
            FontSize = StyleSizes.Body,
            Height = 480,
            Width = 760
        };
        jsonTextBox.Text = EvaluationJson.WriteEditable(shown);
        ScrollViewer.SetVerticalScrollBarVisibility(jsonTextBox, ScrollBarVisibility.Auto);

        var problemBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xB9, 0x1C, 0x1C));
        var noteBrush = (SolidColorBrush)StyleBrushes.Named("HintBrush");
        var messageTextBlock = new TextBlock
        {
            FontSize = StyleSizes.Body,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        void ShowMessage(string text, SolidColorBrush brush)
        {
            messageTextBlock.Text = text;
            messageTextBlock.Foreground = brush;
            messageTextBlock.Visibility = Visibility.Visible;
        }

        // A box that does not read as its type is shown as its default, so the text says what Apply would load, and the line says what was replaced.
        if (editorProblems.Count > 0)
            ShowMessage(string.Join(" ", editorProblems), problemBrush);

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(jsonTextBox);
        panel.Children.Add(messageTextBlock);

        PastedEvaluation? applied = null;
        var dialog = new ContentDialog
        {
            Title = "Raw JSON",
            Content = panel,
            PrimaryButtonText = "Apply",
            SecondaryButtonText = "Copy",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = (Content as FrameworkElement)?.XamlRoot
        };
        dialog.Resources["ContentDialogMaxWidth"] = jsonTextBox.Width + 48;

        dialog.PrimaryButtonClick += (_, args) =>
        {
            applied = EvaluationJson.ReadPasted(jsonTextBox.Text);
            if (applied.Problem is not null)
            {
                args.Cancel = true;
                ShowMessage(applied.Problem, problemBrush);
            }
        };

        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            bool copied = CopyTextToClipboard(jsonTextBox.Text, $"the raw JSON of {shown.Id}");
            ShowMessage(copied ? "Copied the text as shown." : "The text could not be copied; Logs says why.", copied ? noteBrush : problemBrush);
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary || applied?.Evaluation is not { } evaluation)
            return;

        ShowEvaluation(evaluation, stored: null);

        bool known = _evaluations.Any(row => string.Equals(row.Evaluation.Id, evaluation.Id, StringComparison.Ordinal));
        SetFooterPageLine(AppTab.Evaluations, known
            ? $"Applied {evaluation.Id}, unsaved; Save appends its next version."
            : $"Applied {evaluation.Id}, unsaved; Save appends it as a new version.");
    }

    private void ShowEvaluationProblems(IReadOnlyList<string> problems)
    {
        EvaluationProblemsTextBlock.Text = string.Join("\n", problems);
        EvaluationProblemsTextBlock.Visibility = problems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddEvaluationStepButton_Click(object sender, RoutedEventArgs e)
    {
        var kind = EvaluationStepKindComboBox.SelectedIndex >= 0 ? StepKinds[EvaluationStepKindComboBox.SelectedIndex] : EvaluationStepKind.Prompt;
        _evaluationSteps.Add(new TrialStepRow(new EvaluationStep { Kind = kind }));
        RenumberTrialSteps();
    }

    private void RemoveEvaluationStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrialStepRow row })
        {
            _evaluationSteps.Remove(row);
            RenumberTrialSteps();
        }
    }

    private void MoveEvaluationStepUp_Click(object sender, RoutedEventArgs e) => MoveEvaluationStep(sender, -1);

    private void MoveEvaluationStepDown_Click(object sender, RoutedEventArgs e) => MoveEvaluationStep(sender, +1);

    private void MoveEvaluationStep(object sender, int offset)
    {
        if (sender is not FrameworkElement { DataContext: TrialStepRow row })
            return;

        int from = _evaluationSteps.IndexOf(row);
        int to = from + offset;
        if (from < 0 || to < 0 || to >= _evaluationSteps.Count)
            return;

        _evaluationSteps.Move(from, to);
        RenumberTrialSteps();
    }

    private void RenumberTrialSteps()
    {
        for (int index = 0; index < _evaluationSteps.Count; index++)
            _evaluationSteps[index].Number = index + 1;
    }
}

// One evaluation as its card: its name, then category, model, step count and version on one line, and how its latest Run went.
public sealed class EvaluationCard(Evaluation evaluation, EvaluationCardSummary summary)
{
    // Enough rows of the evaluation's trials to hold its latest Run's trials and a trial or two before it.
    public const int TrialsRead = 9;

    public static EvaluationCardSummary Reading { get; } = Unread("Reading trials…");

    // A card whose trials are not known: the line says why, and every trial says nothing rather than guessing.
    public static EvaluationCardSummary Unread(string line) => new(
        line,
        new EvaluationCardTrial(EvaluationWords.EphemeralShortName, string.Empty, string.Empty) { Name = EvaluationWords.EphemeralName },
        new EvaluationCardTrial(EvaluationWords.PersistentShortName, string.Empty, string.Empty) { Name = EvaluationWords.PersistentName },
        false);

    public Evaluation Evaluation { get; } = evaluation;

    public EvaluationCardSummary Summary { get; } = summary;

    public string DisplayName => string.IsNullOrWhiteSpace(Evaluation.Name) ? Evaluation.Id : Evaluation.Name;

    public string QuestionsLine
    {
        get
        {
            int questions = PlayedSteps.QuestionCount(Evaluation);
            return $"{questions} question{(questions == 1 ? string.Empty : "s")} · version {Evaluation.Version}";
        }
    }

    public string DisplayLine =>
        $"{EvaluationWords.Category(Evaluation.Category)} · {Evaluation.Model} · {LogDetail.Plural(PlayedSteps.Of(Evaluation).Count, "step")} · version {Evaluation.Version}";
}

// One step in the editor, as text boxes and combo boxes bind to it; ToStep turns it back into a EvaluationStep for the rules in eve.Data.
// The kind is fixed when the step is added, so a row only ever shows the boxes its kind uses.
public sealed class TrialStepRow : INotifyPropertyChanged
{
    private int _number;
    private readonly string _scoringWord;

    public TrialStepRow(EvaluationStep step)
    {
        Kind = step.Kind;
        Text = step.Text ?? string.Empty;
        ExpectedAnswer = step.ExpectedAnswer ?? string.Empty;
        _scoringWord = EvaluationWords.Scoring(step.Scoring ?? QuestionScoring.Contains);
        MustContain = string.Join(", ", step.MustContain ?? []);
        Rubric = step.Rubric ?? string.Empty;
        FollowUp = step.FollowUp ?? string.Empty;
        FollowUpMaxTries = (step.FollowUpMaxTries ?? 1).ToString(CultureInfo.InvariantCulture);
        Minutes = step.Minutes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ChannelWord = EvaluationWords.Channel(step.Channel ?? EvaluationChannel.Desktop);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public EvaluationStepKind Kind { get; }

    public int Number
    {
        get => _number;
        set
        {
            _number = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayHeading)));
        }
    }

    public string DisplayHeading => $"{Number}. {EvaluationWords.StepKind(Kind)}";

    public string Text { get; set; }
    public string ExpectedAnswer { get; set; }
    public string MustContain { get; set; }
    public string Rubric { get; set; }
    public string FollowUp { get; set; }
    public string FollowUpMaxTries { get; set; }
    public string Minutes { get; set; }
    public string ChannelWord { get; set; }

    // Desktop is the only channel a trial can switch to; telephone is listed only so an older step still shows what it says.
    public IReadOnlyList<string> ChannelChoices
        => ChannelWord == EvaluationWords.Channel(EvaluationChannel.Telephone)
            ? [EvaluationWords.Channel(EvaluationChannel.Desktop), ChannelWord]
            : [EvaluationWords.Channel(EvaluationChannel.Desktop)];

    private QuestionScoring Scoring => Enum.GetValues<QuestionScoring>().FirstOrDefault(value => EvaluationWords.Scoring(value) == _scoringWord);

    public Visibility TextVisibility => Shown(Kind is EvaluationStepKind.Prompt or EvaluationStepKind.Question);
    public Visibility QuestionVisibility => Shown(Kind == EvaluationStepKind.Question);
    public Visibility MinutesVisibility => Shown(Kind == EvaluationStepKind.Wait);
    public Visibility ChannelVisibility => Shown(Kind == EvaluationStepKind.SwitchChannel);

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    // Every field is carried; EvaluationJson.Tidy keeps only the ones this kind uses.
    public EvaluationStep ToStep(List<string> problems)
    {
        int? minutes = null;
        if (Kind == EvaluationStepKind.Wait && Minutes.Trim().Length > 0)
        {
            if (int.TryParse(Minutes.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                minutes = parsed;
            else
                problems.Add($"Step {Number} waits \"{Minutes}\", which is not a whole number of minutes.");
        }

        int? tries = null;
        if (Kind == EvaluationStepKind.Question && FollowUp.Trim().Length > 0)
        {
            if (int.TryParse(FollowUpMaxTries.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                tries = parsed;
            else
                problems.Add($"Step {Number} has follow-up tries \"{FollowUpMaxTries}\", which is not a whole number.");
        }

        return new EvaluationStep
        {
            Kind = Kind,
            Text = Text,
            ExpectedAnswer = ExpectedAnswer,
            Scoring = Scoring,
            // The editor no longer draws must-contain, so a contains question with none takes its expected answer, which is what the two always held.
            MustContain = MustContain.Trim().Length == 0 && Scoring == QuestionScoring.Contains && ExpectedAnswer.Trim().Length > 0
                ? [ExpectedAnswer.Trim()]
                : MustContain.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Rubric = Rubric,
            FollowUp = FollowUp,
            FollowUpMaxTries = tries,
            Minutes = minutes,
            Channel = Enum.GetValues<EvaluationChannel>().FirstOrDefault(value => EvaluationWords.Channel(value) == ChannelWord)
        };
    }
}
