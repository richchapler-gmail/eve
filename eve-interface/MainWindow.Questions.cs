using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas;

// The Questions page: one set's loaded questions, each with its contest, narrowed by contest and by a word; a question expands to contest it.
public sealed partial class MainWindow
{
    private bool _questionsReady;
    private bool _questionsLoading;
    private IReadOnlyList<LongMemEvalQuestion> _questionsLoaded = [];
    private IReadOnlyDictionary<string, ContestStanding> _questionsStandings = new Dictionary<string, ContestStanding>(StringComparer.Ordinal);
    private string _questionsSearch = string.Empty;
    private string? _questionsExpanded;

    // Each question dark blue with white letters, as the evaluation pages draw their boxes.
    private static readonly Color QuestionsQuietInk = Color.FromArgb(0xFF, 0xC9, 0xD6, 0xE3);

    private void PrepareQuestionsControls()
    {
        if (_questionsReady)
            return;
        _questionsReady = true;
    }

    private async void QuestionsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(AppTab.Questions);
                PrepareQuestionsControls();
            },
            () => RunFooterActivityAsync("Questions", "Reading the questions", () => RefreshQuestionsAsync()));
    }

    private async void RefreshQuestionsButton_Click(object sender, RoutedEventArgs e)
        => await RunFooterActivityAsync("Questions", "Reading the questions", () => RefreshQuestionsAsync());

    // Setting the first choices while the controls are prepared also raises this, so it waits until they are ready.
    private async void QuestionsFlavor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_questionsReady || _fillingLoadedSets)
            return;
        _questionsExpanded = null;
        await RunFooterActivityAsync("Questions", "Reading the questions", () => RefreshQuestionsAsync());
    }

    private void QuestionsContestedCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_questionsReady)
            DrawQuestions();
    }

    private void QuestionsSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _questionsSearch = args.QueryText.Trim();
        DrawQuestions();
    }

    // Emptying the box, by its clear button or by deleting the word, brings every question back without pressing search.
    private void QuestionsSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (sender.Text.Trim().Length > 0 || _questionsSearch.Length == 0)
            return;
        _questionsSearch = string.Empty;
        DrawQuestions();
    }

    private LongMemEvalFlavor? QuestionsFlavor() => ChosenSet(QuestionsFlavorComboBox);

    private async Task RefreshQuestionsAsync()
    {
        PrepareQuestionsControls();
        string? waitLine = PageWaitLine("Questions", _graphStore is not null, () => RefreshQuestionsAsync(),
            "Questions are not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _graphStore is null)
        {
            ShowQuestionsStatus(statusLine);
            return;
        }
        if (_questionsLoading)
            return;

        _questionsLoading = true;
        RefreshQuestionsButton.IsEnabled = false;
        ShowQuestionsStatus(string.Empty);
        try
        {
            FillLoadedSets(QuestionsFlavorComboBox, await ReadLoadedSetsAsync().ConfigureAwait(true));
            if (QuestionsFlavor() is not { } flavor)
            {
                _questionsLoaded = [];
                QuestionsListPanel.Children.Clear();
                ShowQuestionsStatus("No benchmark is loaded yet; download and import one on Data, Benchmarks.");
                return;
            }
            string body = await _graphStore.QueryAsync(LongMemEvalPublication.QuestionsQuery(flavor.Id, null), CancellationToken.None).ConfigureAwait(true);
            _questionsLoaded = LongMemEvalPublication.ReadQuestions(KustoTable.Read(body));
            await ReadQuestionStandingsAsync().ConfigureAwait(true);
            if (_questionsLoaded.Count == 0)
            {
                QuestionsListPanel.Children.Clear();
                ShowQuestionsStatus($"{flavor.Title} is not loaded; import it on Data, Benchmarks.");
                return;
            }
            DrawQuestions();
        }
        catch (Exception ex)
        {
            string? reason = ReadFailureLine("Questions", ex, () => RefreshQuestionsAsync());
            ShowQuestionsStatus(reason is null ? string.Empty : "Unable to read the questions from Data Explorer. " + reason);
            if (reason is not null)
                ReportFooterActivityFailure("Unable to read the questions from Data Explorer. " + reason);
        }
        finally
        {
            _questionsLoading = false;
            RefreshQuestionsButton.IsEnabled = true;
        }
    }

    private async Task ReadQuestionStandingsAsync()
    {
        if (_graphStore is null)
            return;
        _questionsStandings = ContestedQuestionsTable.ReadStandings(KustoTable.Read(
            await _graphStore.QueryAsync(ContestedQuestionsTable.StandingsQuery, CancellationToken.None).ConfigureAwait(true)));
    }

    // A new list opens at the top; expanding, collapsing or contesting a question redraws in place.
    // The page's line is its footer line: why there is nothing to show, or the counts once there is.
    private void ShowQuestionsStatus(string line) => SetFooterPageLine(AppTab.Questions, line);

    private void DrawQuestions(bool toTop = true)
    {
        QuestionsListPanel.Children.Clear();
        if (_questionsLoaded.Count == 0)
            return;
        var shown = QuestionList.Shown(_questionsLoaded, _questionsStandings, QuestionsUncontestedCheckBox.IsChecked == true, QuestionsContestedCheckBox.IsChecked == true, _questionsSearch);
        int contested = _questionsLoaded.Count(question => QuestionList.IsContested(question.QuestionId, _questionsStandings));
        ShowQuestionsStatus(QuestionList.CountLine(_questionsLoaded.Count, contested, shown.Count));
        foreach (var question in shown.Take(QuestionList.MostDrawn))
            QuestionsListPanel.Children.Add(QuestionRow(question));
        // Kept where the longer list was scrolled to, a search's few cards floated below empty space.
        if (toTop)
            QuestionsScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
    }

    // A question's id and type, the question, its expected answer and, when contested, the word Contested in bold inside a white edge, so the
    // contest reads without telling colours apart. Pressing the question's lines expands its contest; pressing them again collapses it.
    private FrameworkElement QuestionRow(LongMemEvalQuestion question)
    {
        _questionsStandings.TryGetValue(question.QuestionId, out var standing);
        bool contested = standing?.Contested == true;
        bool expanded = _questionsExpanded == question.QuestionId;

        var lines = new StackPanel { Spacing = 2, Background = new SolidColorBrush(Colors.Transparent) };
        var heading = new TextBlock { FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(QuestionsQuietInk), TextWrapping = TextWrapping.Wrap };
        if (contested)
            heading.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "Contested · ", FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = new SolidColorBrush(Colors.White) });
        heading.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{question.QuestionId} · {question.QuestionType}" });
        // The question first and a point larger, then what is expected, then the id and the benchmark's own type.
        lines.Children.Add(new TextBlock { Text = question.Question, FontSize = StyleSizes.SectionHeading, Foreground = new SolidColorBrush(Colors.White), TextWrapping = TextWrapping.Wrap });
        lines.Children.Add(new TextBlock { Text = "Expected: " + question.Answer, FontSize = StyleSizes.Body, Foreground = new SolidColorBrush(QuestionsQuietInk), TextWrapping = TextWrapping.Wrap });
        // The question's own conversation, the sessions loaded before it is asked, on Conversation.
        var open = StandardButtons.Small("\uE8BD", "Conversation", "Open the conversation this question is asked after");
        open.HorizontalAlignment = HorizontalAlignment.Right;
        open.VerticalAlignment = VerticalAlignment.Bottom;
        open.Click += (_, _) => OpenQuestionsConversation(question);
        // Its press is its own, never also the card's expand.
        open.Tapped += (_, args) => args.Handled = true;
        var footing = new Grid { ColumnSpacing = 8 };
        footing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footing.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.VerticalAlignment = VerticalAlignment.Bottom;
        footing.Children.Add(heading);
        Grid.SetColumn(open, 1);
        footing.Children.Add(open);
        footing.Margin = new Thickness(0, 4, 0, 0);
        footing.Background = new SolidColorBrush(Colors.Transparent);
        void Expand(object _, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs __)
        {
            _questionsExpanded = expanded ? null : question.QuestionId;
            DrawQuestions(toTop: false);
        }
        lines.Tapped += Expand;
        footing.Tapped += Expand;

        // The footing takes the last row, so on a row of cards stretched to the tallest every Conversation button sits at its card's bottom right.
        var inside = new Grid { RowSpacing = 6 };
        inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inside.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        inside.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inside.Children.Add(lines);
        if (expanded)
        {
            var box = new Controls.ContestBox();
            box.Show(ContestedQuestionsTable.StandingLine(standing), contested);
            box.Write = (contest, because) => WriteContestAsync(question.QuestionId, contest, because, box, () => _ = RedrawQuestionStandingsAsync());
            Grid.SetRow(box, 1);
            inside.Children.Add(box);
        }
        Grid.SetRow(footing, 3);
        inside.Children.Add(footing);

        return new Border
        {
            Background = new SolidColorBrush(AuthorSelectedColor),
            BorderBrush = new SolidColorBrush(contested ? Colors.White : AuthorSelectedColor),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 6),
            Child = inside
        };
    }

    private async Task RedrawQuestionStandingsAsync()
    {
        try
        {
            await ReadQuestionStandingsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowQuestionsStatus("The contest was written; reading it back failed: " + DescribeReadFailure("Questions", ex));
            return;
        }
        DrawQuestions(toTop: false);
    }


    // A question opened from Questions, drawn on Conversation in place of the breadcrumb's until the breadcrumb or the side bar is used.
    private sealed record QuestionsConversation(LongMemEvalQuestion Question, IReadOnlyList<EvaluationBox>? Sessions, string? Problem);

    private QuestionsConversation? _conversationFromQuestions;

    private async void OpenQuestionsConversation(LongMemEvalQuestion question)
    {
        _conversationFromQuestions = new QuestionsConversation(question, null, null);
        ShowTab(AppTab.Conversation);
        DrawConversationPage();
        if (_graphStore is null)
            return;
        try
        {
            var keys = question.SessionKeys.Distinct(StringComparer.Ordinal).ToArray();
            var turns = keys.Length == 0
                ? new Dictionary<string, IReadOnlyList<LongMemEvalTurn>>()
                : LongMemEvalPublication.ReadTurns(KustoTable.Read(await _graphStore.QueryAsync(LongMemEvalPublication.TurnsQuery(keys), CancellationToken.None).ConfigureAwait(true)));
            var box = EvaluationStructure.BenchmarkQuestions([question.QuestionId], [question], turns).FirstOrDefault();
            if (_conversationFromQuestions?.Question.QuestionId == question.QuestionId)
                _conversationFromQuestions = new QuestionsConversation(question, box?.Children ?? [], null);
        }
        catch (Exception ex)
        {
            if (_conversationFromQuestions?.Question.QuestionId == question.QuestionId)
                _conversationFromQuestions = new QuestionsConversation(question, null, "The conversation could not be read: " + DescribeReadFailure("Conversation", ex));
        }
        if (_selectedTab == AppTab.Conversation)
            DrawConversationPage();
    }

    private void DrawQuestionsConversation(QuestionsConversation opened)
    {
        if (opened.Sessions is not { } sessions)
        {
            ConversationStatusTextBlock.Text = opened.Problem ?? $"Reading the conversation of {opened.Question.QuestionId}…";
            return;
        }
        ConversationStatusTextBlock.Text = $"{opened.Question.QuestionId} · {opened.Question.Question}";
        DrawConversationSessions(sessions, questionId: opened.Question.QuestionId);
    }
}
