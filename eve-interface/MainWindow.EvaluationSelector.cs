using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Providers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI;

namespace maas;

// The side bar's Evaluations group: its first row chooses the evaluation, and Responses, Runs and Enrichment below it work on that one.
// The choice is kept across pages and restarts.
public sealed partial class MainWindow
{
    private const string SelectedEvaluationSetting = "EvaluationSelectorEvaluationId";
    private string? _selectedEvaluationId;
    private bool _selectedEvaluationRead;
    private bool _evaluationSelectorFilling;

    // The selector's first choice makes an evaluation rather than choosing one. Every evaluation follows it, so an evaluation's choice is its
    // card's index plus one.
    private const string NewEvaluationChoice = "<New evaluation>";

    // The selector lists the evaluations in the order the page reads them, newest created first, and keeps the one chosen; none chosen is the newest.
    private void FillEvaluationSelector()
    {
        if (!_selectedEvaluationRead)
        {
            _selectedEvaluationId = LocalSetting.Read(SelectedEvaluationSetting);
            _selectedEvaluationRead = true;
        }

        _evaluationSelectorFilling = true;
        try
        {
            var cards = _evaluations.ToList();
            EvaluationSelectorComboBox.ItemsSource = new[] { NewEvaluationChoice }.Concat(cards.Select(card => card.DisplayName)).ToList();
            int index = _selectedEvaluationId is null ? -1 : cards.FindIndex(card => card.Evaluation.Id == _selectedEvaluationId);
            if (index < 0 && cards.Count > 0)
            {
                index = 0;
                _selectedEvaluationId = cards[0].Evaluation.Id;
            }
            EvaluationSelectorComboBox.SelectedIndex = index < 0 ? -1 : index + 1;
        }
        finally
        {
            _evaluationSelectorFilling = false;
        }
    }

    private void EvaluationSelectorComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_evaluationSelectorFilling)
            return;
        int choice = EvaluationSelectorComboBox.SelectedIndex;
        if (choice == 0)
        {
            // Making one leaves the chosen evaluation chosen until the new one is saved.
            FillEvaluationSelector();
            NewEvaluationButton_Click(sender, new RoutedEventArgs());
            return;
        }
        int index = choice - 1;
        if (index < 0 || index >= _evaluations.Count)
            return;

        ChooseEvaluation(_evaluations[index].Evaluation.Id);
    }

    // The one way an evaluation is chosen, from the selector or by opening its box on Evaluation, so both show it the same way.
    private void ChooseEvaluation(string id)
    {
        _selectedEvaluationId = id;
        LocalSetting.Write(SelectedEvaluationSetting, _selectedEvaluationId);
        _authorPage = 0;
        FillEvaluationSelector();
        DrawAuthorDetail(null);
    }

    // The chosen evaluation's card alone, or every card while nothing is chosen.
    private List<EvaluationCard> SelectedEvaluationCards(List<EvaluationCard> cards)
        => _selectedEvaluationId is { } id && cards.FirstOrDefault(card => card.Evaluation.Id == id) is { } chosen ? [chosen] : cards;

    private EvaluationCard? SelectedEvaluationCard()
        => _selectedEvaluationId is { } id ? _evaluations.FirstOrDefault(card => card.Evaluation.Id == id) : null;

    // Conversation: the breadcrumb question's whole thread, every session and turn in order, in a frame that scrolls under a search that
    // highlights the turns holding a word.
    private async void ConversationTabButton_Click(object sender, RoutedEventArgs e)
    {
        // From the side bar Conversation follows the breadcrumb again, not a question opened from Questions.
        _conversationFromQuestions = null;
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(AppTab.Conversation);
                PrepareEvaluationsControls();
                DrawAuthorDetail(null);
            },
            () => RunFooterActivityAsync("Evaluation", "Reading evaluations", () => RefreshEvaluationsAsync()));
    }

    // The word searched for, kept as the question changes, so the same word can be looked for in each.
    private string _conversationSearch = string.Empty;

    private static readonly Windows.UI.Color ConversationMatchColor = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xF1, 0xA6);

    private void ConversationSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _conversationSearch = args.QueryText.Trim();
        DrawConversationPage();
    }

    // The boxes exist before the page is first drawn, so a change before then has nothing to redraw.
    private void ConversationPackedCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (ConversationContentPanel is not null && _selectedTab == AppTab.Conversation)
            DrawConversationPage();
    }

    // Emptying the box, by its clear button or by deleting the word, brings the whole thread back without pressing search.
    private void ConversationSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (sender.Text.Trim().Length > 0 || _conversationSearch.Length == 0)
            return;
        _conversationSearch = string.Empty;
        DrawConversationPage();
    }

    // A turn as a chat draws it, the user's on the left and the assistant's on the right; a searched word is marked and every other turn shrinks,
    // and a packed turn says so in words, so it reads without telling colours apart.
    private static Grid ConversationBubble(bool isUser, string said, string word, bool keepSize = false, string? name = null)
    {
        said = said.TrimStart();
        bool searching = word.Length > 0;
        bool holds = HistorySearch.Holds(said, word);
        bool small = searching && !holds && !keepSize;
        string speaker = ConversationSpeaker.Label(isUser, name) + ": ";
        // 11 point, a size under body text, so more of a long thread fits; a shrunk turn is half that.
        var text = AuthorText(string.Empty, small ? 5.5 : 11, ChatContainerChrome.BubbleInk);
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = speaker, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        int offset = speaker.Length;
        var marks = new Microsoft.UI.Xaml.Documents.TextHighlighter { Background = new SolidColorBrush(ConversationMatchColor), Foreground = new SolidColorBrush(Colors.Black) };
        // Her **bold** is drawn bold with its marks dropped, and a searched word is marked inside it.
        foreach (var segment in MarkdownBold.Split(said))
            foreach (var (piece, match) in HistorySearch.Pieces(segment.Text, word))
            {
                var run = new Microsoft.UI.Xaml.Documents.Run { Text = piece };
                if (segment.Marked || match)
                    run.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
                if (match)
                    marks.Ranges.Add(new Microsoft.UI.Xaml.Documents.TextRange { StartIndex = offset, Length = piece.Length });
                text.Inlines.Add(run);
                offset += piece.Length;
            }
        if (marks.Ranges.Count > 0)
            text.TextHighlighters.Add(marks);
        // One line until pressed, and pressed again back to one, so a thread reads as its turns; a turn holding the searched word opens whole.
        // The owner asked on 2026-12-05 for each side to be a single line that expands when pressed.
        void ShowWhole(bool whole) => Controls.ExpandOnPress.Show(text, whole);
        ShowWhole(holds);
        var bubble = new Border
        {
            Child = text,
            Padding = small ? new Thickness(8, 1, 8, 1) : new Thickness(10, 4, 10, 4),
            CornerRadius = ChatContainerChrome.BubbleCornerRadius(isUser),
            BorderThickness = new Thickness(holds ? 2 : 1),
            BorderBrush = holds ? new SolidColorBrush(AuthorHeadingColor) : ChatContainerChrome.BubbleBorderBrush(isUser),
            Background = ChatContainerChrome.BubbleBackground(isUser)
        };
        bubble.Tapped += (_, tapped) =>
        {
            tapped.Handled = true;
            ShowWhole(text.MaxLines == 1);
        };
        ToolTipService.SetToolTip(bubble, "Press to expand; press again to collapse");
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(isUser ? 0 : 10, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(isUser ? 10 : 0, GridUnitType.Star) });
        Grid.SetColumn(bubble, 1);
        row.Children.Add(bubble);
        return row;
    }

    private void DrawConversationPage()
    {
        ConversationContentPanel.Children.Clear();
        ConversationMatchesTextBlock.Text = string.Empty;
        ConversationStatusTextBlock.Visibility = Visibility.Visible;
        if (_conversationFromQuestions is { } opened)
        {
            DrawQuestionsConversation(opened);
            return;
        }
        if (RunReviewRuns(ConversationStatusTextBlock) is not { } runs || SelectedEvaluationCard() is not { } card)
            return;
        var run = runs[RunReviewRunIndex(runs)];
        var question = run.Questions.FirstOrDefault(candidate => candidate.QuestionId == _breadcrumbQuestionId) ?? RunReview.MissesFirst(run.Questions).FirstOrDefault();
        var evaluation = card.Evaluation;
        IReadOnlyList<EvaluationBox>? benchmarkQuestions = null;
        if (evaluation.Benchmark is not null && !_authorBenchmarkQuestions.TryGetValue(BenchmarkKey(evaluation), out benchmarkQuestions))
            _ = ReadAuthorBenchmarkQuestionsAsync(card);
        var asked = EvaluationStructure.Build(evaluation, evaluation.PlayedTrials, benchmarkQuestions) is { Children.Count: > 0 } structure ? structure.Children[0].Children : [];
        if (question is null || question.Number < 1 || question.Number > asked.Count)
        {
            ConversationStatusTextBlock.Visibility = Visibility.Visible;
            ConversationStatusTextBlock.Text = question is null ? "This run asked no questions yet."
                : evaluation.Benchmark is not null && _authorBenchmarkProblems.TryGetValue(BenchmarkKey(evaluation), out string? problem) ? problem
                : $"Reading the conversation of question {question.Number.ToString(CultureInfo.InvariantCulture)}…";
            return;
        }
        ConversationStatusTextBlock.Visibility = Visibility.Collapsed;
        // What the run packed for the trial with memory, so each bubble can say whether it went into the prompt.
        var remembered = question.Answers.FirstOrDefault(answer => answer.PackedPrompt.Length > 0);
        DrawConversationSessions(asked[question.Number - 1].Children, remembered?.PackedPrompt ?? string.Empty, question.QuestionId, TurnScore.Read(remembered?.RecallJson));
    }

    // A question's sessions as a chat draws a thread, every turn shown, a searched word marked where it occurs.
    private void DrawConversationSessions(IReadOnlyList<EvaluationBox> sessions, string packedPrompt = "", string? questionId = null,
        IReadOnlyDictionary<DateTimeOffset, TurnScore>? scores = null)
    {
        var speakers = LoCoMoConversion.SpeakersOf(questionId);
        bool searching = _conversationSearch.Length > 0;
        int matches = 0;
        int packedTurns = 0;
        foreach (var session in sessions)
        {
            // Each session a box of its own, the standard blue one, its turns on white inside.
            var turns = new StackPanel { Spacing = 4 };
            ConversationContentPanel.Children.Add(new Controls.ExpandingBox
            {
                Title = session.Heading,
                Reference = session.Detail,
                IsExpanded = true,
                Body = Controls.HeadedFrame.Create(null, turns, Controls.FrameTone.Light),
                Margin = new Thickness(0, ConversationContentPanel.Children.Count == 0 ? 0 : 8, 0, 0)
            });
            // Each user line and the reply after it in one frame, as Eve keeps them as one turn; the turn is packed or not as a whole.
            var lines = session.Children.SelectMany(conversation => conversation.Children).Select(turn => ConversationLine.Split(turn.Detail));
            int exchange = 0;
            foreach (var (user, assistant) in ConversationLine.Pairs(lines))
            {
                exchange++;
                // Each turn's recall score, found by the time it was recorded at; a turn packed only as the Turn Before another says TURN BEFORE.
                TurnScore? score = session.At is { } at && scores is not null && scores.TryGetValue(TurnScore.TimeOf(at, exchange), out var found) ? found : null;
                // The frame is what was packed: a packed turn's frame has a dark edge and the app's one badge, PACKED, off its corner.
                bool packed = score?.Packed == true || ConversationLine.Packed(user, packedPrompt) || ConversationLine.Packed(assistant, packedPrompt);
                if (!(packed ? ConversationPackedCheckBox.IsChecked == true : ConversationNotPackedCheckBox.IsChecked == true))
                    continue;
                var pair = new StackPanel { Spacing = 3 };
                // While a word is searched only the turns holding it keep their size, so full size reads as a match; the frame and badge still say packed.
                bool holds = HistorySearch.Holds(user, _conversationSearch) || HistorySearch.Holds(assistant, _conversationSearch);
                bool keepSize = _conversationSearch.Length > 0 ? holds : packed;
                if (user is not null)
                    pair.Children.Add(ConversationBubble(true, user, _conversationSearch, keepSize, speakers?.User));
                if (assistant is not null)
                    pair.Children.Add(ConversationBubble(false, assistant, _conversationSearch, keepSize, speakers?.Assistant));
                var frame = new Border
                {
                    Child = pair,
                    Padding = new Thickness(5, 3, 5, 3),
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(packed ? 2 : 1),
                    BorderBrush = packed ? new SolidColorBrush(AuthorHeadingColor) : new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xB8, 0xC7, 0xD6)),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF))
                }.WithCornerBadge(packed
                    ? new Controls.StatusBadge { State = Controls.BadgeState.Confirmed, Text = score?.Packed == true ? score.BadgeText : "PACKED" }
                    : score is { Score.Length: > 0 } ? new Controls.StatusBadge { State = Controls.BadgeState.Unconfirmed, Text = score.BadgeText } : null);
                // Every frame stops short of the edge by the badge's overhang, so a badge is never cut off and packed and unpacked frames line up.
                frame.Margin = new Thickness(frame.Margin.Left, frame.Margin.Top, CornerBadge.OverhangRight + 2, frame.Margin.Bottom);
                turns.Children.Add(frame);
                if (packed)
                    packedTurns++;
                matches += (HistorySearch.Holds(user, _conversationSearch) ? 1 : 0) + (HistorySearch.Holds(assistant, _conversationSearch) ? 1 : 0);
            }
        }
        // Only a run that packed nothing says so here; the packed turns themselves are marked in the thread.
        string packedLine = packedPrompt.Length > 0 && packedTurns == 0 ? "the run packed none of these turns" : string.Empty;
        ConversationMatchesTextBlock.Text = string.Join(" · ", new[] { searching ? HistorySearch.MatchesLine(matches, _conversationSearch) : string.Empty, packedLine }.Where(part => part.Length > 0));
        ConversationThreadScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
    }

    // Every box on History and Run: dark blue, its title a section heading with what it reports under it, and what it holds on white at 12, a box
    // inside it a point smaller.
    // A heading line pressed calls pressed, where the box expands and collapses; with no body it shows the heading alone. An action, such as Detail,
    // stands at the heading's right, outside what a press expands, so it takes no width from the body.
    private static Border RunReviewBox(string title, string? right, FrameworkElement? body, Action? pressed = null, FrameworkElement? action = null)
    {
        var heading = AuthorText(title, StyleSizes.SectionHeading, Colors.White, selectable: false);
        heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        FrameworkElement line = heading;
        if (right is { Length: > 0 })
        {
            // Under the title rather than beside it: an Auto column beside a star one took the width and squeezed the title to a letter a line.
            var said = AuthorText(right, StyleSizes.Body, Colors.White, selectable: false);
            said.TextWrapping = TextWrapping.Wrap;
            line = new StackPanel { Spacing = 2, Children = { heading, said } };
        }
        if (pressed is not null)
        {
            var hit = new Grid { Background = new SolidColorBrush(Colors.Transparent), Children = { line } };
            hit.Tapped += (_, _) => pressed();
            line = hit;
        }
        if (action is not null)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 1);
            row.Children.Add(line);
            row.Children.Add(action);
            line = row;
        }
        var panel = new StackPanel { Spacing = 6, Children = { line } };
        if (body is not null)
            panel.Children.Add(Controls.HeadedFrame.Create(null, body, Controls.FrameTone.Light));
        // As much dark blue at the sides as under the white.
        return new Border { Background = new SolidColorBrush(AuthorSelectedColor), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6, 8, 8), Child = panel };
    }
}
