using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// The breadcrumb over the Evaluations group, evaluation › run › question, which each page of the group draws from.
public sealed partial class MainWindow
{
    private string? _breadcrumbRunId;
    private string? _breadcrumbQuestionId;
    private bool _breadcrumbFilling;
    private IReadOnlyList<AuthorRun> _breadcrumbRuns = [];

    // Redrawn with History, since that is when the chosen evaluation's runs have been read; a choice already made is kept.
    private void UpdateBreadcrumb()
    {
        var card = SelectedEvaluationCard();
        _breadcrumbRuns = card is not null && _authorRuns.TryGetValue(card.Evaluation.Id, out var read) ? read.Runs : [];

        _breadcrumbFilling = true;
        try
        {
            BreadcrumbRunComboBox.ItemsSource = _breadcrumbRuns
                .Select((run, index) => AuthorRunHeading(run, _breadcrumbRuns.Count - index))
                .ToList();
            int runIndex = _breadcrumbRuns.ToList().FindIndex(run => run.Run.RunId == _breadcrumbRunId);
            if (runIndex < 0 && _breadcrumbRuns.Count > 0)
                runIndex = 0;
            BreadcrumbRunComboBox.SelectedIndex = runIndex;
            _breadcrumbRunId = runIndex >= 0 ? _breadcrumbRuns[runIndex].Run.RunId : null;
            FillBreadcrumbQuestions();
        }
        finally
        {
            _breadcrumbFilling = false;
        }
    }

    private AuthorRun? BreadcrumbRun() => _breadcrumbRuns.FirstOrDefault(run => run.Run.RunId == _breadcrumbRunId);

    private void FillBreadcrumbQuestions()
    {
        var questions = BreadcrumbRun()?.Questions ?? [];
        BreadcrumbQuestionComboBox.ItemsSource = questions.Select(question =>
        {
            string asked = question.Prompt.ReplaceLineEndings(" ").Trim();
            return $"Question {question.Number.ToString(CultureInfo.InvariantCulture)} · {(asked.Length > 70 ? asked[..70].TrimEnd() + "…" : asked)}";
        }).ToList();
        int index = questions.ToList().FindIndex(question => question.QuestionId == _breadcrumbQuestionId);
        BreadcrumbQuestionComboBox.SelectedIndex = index;
        if (index < 0)
            _breadcrumbQuestionId = null;
    }

    private void BreadcrumbRunComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_breadcrumbFilling)
            return;
        int index = BreadcrumbRunComboBox.SelectedIndex;
        if (index < 0 || index >= _breadcrumbRuns.Count)
            return;
        _breadcrumbRunId = _breadcrumbRuns[index].Run.RunId;
        _breadcrumbFilling = true;
        try
        {
            FillBreadcrumbQuestions();
        }
        finally
        {
            _breadcrumbFilling = false;
        }
        ShowBreadcrumbQuestion();
    }

    private void BreadcrumbQuestionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_breadcrumbFilling)
            return;
        var questions = BreadcrumbRun()?.Questions ?? [];
        int index = BreadcrumbQuestionComboBox.SelectedIndex;
        if (index < 0 || index >= questions.Count)
            return;
        _breadcrumbQuestionId = questions[index].QuestionId;
        _conversationFromQuestions = null;
        ShowBreadcrumbQuestion();
    }

    // The breadcrumb's question on whichever page of the group is open: Run and Conversation draw it.
    private void ShowBreadcrumbQuestion()
    {
        if (_selectedTab == AppTab.Run)
            DrawRunPage();
        else if (_selectedTab == AppTab.Conversation)
            DrawConversationPage();
    }

    // One row in ContestedQuestions, then the contested set read again so every draw and every page see it, and the page drawn again.
    private async Task WriteContestAsync(string questionId, bool contested, string because, Controls.ContestBox box, Action redraw)
    {
        if (_graphStore is null)
            return;
        try
        {
            string source = ContestedQuestionsTable.SourceOf(questionId);
            await _graphStore.ExecuteCommandAsync(ContestedQuestionsTable.AppendCommand(
                source, questionId, contested, SignedInAuthor(), because, ContestedQuestionsTable.ReferenceOf(source), DateTimeOffset.UtcNow),
                CancellationToken.None).ConfigureAwait(true);
            await ReadContestedQuestionsAsync().ConfigureAwait(true);
            box.ClearReason();
            redraw();
        }
        catch (Exception exception)
        {
            // The presses come back as they stood, and the line says why nothing was written.
            box.Show(string.Empty, _contestedQuestionIds.Contains(questionId));
            box.Say($"The contest could not be written: {DescribeReadFailure("Contest", exception)}");
        }
    }
}
