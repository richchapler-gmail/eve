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

// A question, drawn one way wherever it appears: Questions, a challenge's evidence and each trial pass it its number and what it opens to first,
// and get back the line, its badge, every memory's results and its sessions and graph.
public sealed partial class MainWindow
{
    // What a question view needs: the evaluation, run, question and number, and the path that keeps it expanded; the rest narrow it to one
    // trial's answer, one memory's judgment or another badge, each defaulting to the question's own.
    private sealed record QuestionViewOptions(EvaluationCard Card, AuthorRun? Run, EvaluationBox Question, int Number, string Path)
    {
        public IReadOnlyList<QuestionResult>? Results { get; init; }
        public RunAnswer? TrialAnswer { get; init; }
        public UIElement? Trailing { get; init; }
        public Controls.StatusBadge? Badge { get; init; }
        public string? Memory { get; init; }
        public TrialRow? Trial { get; init; }
        // Dark blue with white letters where what holds it is white, and its heading one point under its parent's.
        public bool Dark { get; init; }

        // The question opens onto its own blue and its sessions are white, for the Conversation page's dark list.
        public bool LightHistory { get; init; }
        public double TitleSize { get; init; } = 12;
        // Only the question's line: Questions shows what was asked, and the passes what was answered and how it scored.
        public bool QuestionOnly { get; init; }
    }

    // Blocks at one level: the Question, opening to its loaded sessions beside their graph; the Response, the asked session and
    // what Eve was given; and the Judgment, the score card of a trial's own answer or of each memory's lowest-scoring one.
    private FrameworkElement QuestionView(QuestionViewOptions view)
    {
        var (card, run, question, questionNumber, path) = (view.Card, view.Run, view.Question, view.Number, view.Path);
        var results = view.Results ?? (run is null ? [] : WorstOffenders.Results(run.Questions, AuthorPassesOf(card, run)));
        var historyTrial = view.Trial ?? run?.Run.Trials
            .Where(candidate => candidate.MemoryType == EvaluationWords.MemoryType(MemoryParameter.Persistent))
            .OrderBy(candidate => Math.Max(1, candidate.RunNumber))
            .FirstOrDefault();
        string label = BuildReport.QuestionLabel(questionNumber);
        var own = results.Where(result => result.Label == label && (view.Memory is null || result.Memory == view.Memory)).ToArray();
        string number = questionNumber.ToString(CultureInfo.InvariantCulture);

        var blocks = new StackPanel { Spacing = 6 };
        // Copy at the line's right takes the whole question as text: the question, every session's turns in full, the answer and the judgment.
        var answered = historyTrial is null ? null : run?.Questions.FirstOrDefault(candidate => candidate.Number == questionNumber)?.Answers.FirstOrDefault(answer => answer.TrialId == historyTrial.TrialId);
        // One small button per piece, its word beside the icon, All first.
        var pieces = QuestionPieces(question, questionNumber, answered);
        string all = string.Join("\n\n", pieces.Where(piece => piece.Name != "All Sessions").Select(piece => piece.Text));
        var copy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        // Each session copies from its own row, so the bar holds only the pieces that span them and stays one short line.
        foreach (var (name, text) in new[] { ("All", all) }.Concat(pieces.Where(piece => !piece.Name.StartsWith("Session ", StringComparison.Ordinal))))
        {
            var button = AuthorWordButton("\uE8C8", name, $"Copy {(name == "All" ? "all of this question" : name.ToLowerInvariant())} as text");
            button.Click += (sender, _) => CopyTextToClipboard(text, name.ToLowerInvariant(), sender);
            copy.Children.Add(button);
        }
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { copy } };
        if (view.Trailing is not null)
            right.Children.Add(view.Trailing);
        blocks.Children.Add(AuthorQuestionRow(question, questionNumber, path,
            () => AuthorQuestionHistory(card, question, questionNumber, historyTrial, run, path, askedOnly: false, light: view.LightHistory),
            right, view.Badge ?? QuestionBadge(run, questionNumber), view.Dark, view.TitleSize, view.LightHistory));
        // What belongs to the question sits inside its box, a point smaller.
        var inner = new StackPanel { Spacing = 6, Margin = new Thickness(12, 0, 0, 0) };
        double innerSize = Math.Max(10, view.TitleSize - 1);
        if (view.QuestionOnly)
            return AuthorQuestionBox(blocks, inner, view.Dark);

        // A question is answered once by each memory in each pass: a trial shows its own answer, and elsewhere each memory its lowest-scoring one.
        (string Memory, RunAnswer? Answer)[] shown = view.TrialAnswer is { } trialAnswer
            ? new[] { (trialAnswer.MemoryLabel, (RunAnswer?)trialAnswer) }
            : own.Select(result => (result.Memory, LowestAnswerOf(run, questionNumber, result))).ToArray();
        if (shown.Length == 0)
            return AuthorQuestionBox(blocks, inner, view.Dark);

        // Named Response, not Answer, which is a response a judgment approves:
        // eve-documentation/DECISIONS.md#decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer
        var answer = shown.Select(pair => pair.Answer).FirstOrDefault(candidate => candidate is not null) ?? answered;
        if (answer is not null)
        {
            var answerTrial = run?.Run.Trials.FirstOrDefault(trial => trial.TrialId == answer.TrialId) ?? historyTrial;
            string said = MarkdownPlainText.Strip(answer.Response).Replace('\n', ' ');
            inner.Children.Add(AuthorLine($"Response #{number}", $"{answer.MemoryLabel}: {said}", $"{path}/answer", view.Dark, () =>
            {
                var panel = new StackPanel { Spacing = 6 };
                panel.Children.Add(AuthorQuestionHistory(card, question, questionNumber, answerTrial, run, $"{path}/answer", askedOnly: true, response: answer.Response));
                if (answer.PackedPrompt is { Length: > 0 } packed)
                    panel.Children.Add(AuthorLine("Packed Prompt", $"what the model was given, {packed.Length.ToString("N0", CultureInfo.InvariantCulture)} characters", $"{path}/answer/packed", dark: false,
                        () => AuthorPackedPrompt(packed, Math.Max(10, innerSize - 1)), twoLines: true, titleSize: Math.Max(10, innerSize - 1)));
                return panel;
            }, twoLines: true, titleSize: innerSize));
        }

        // The score breakdown, each criterion's points and the judge's reason, on the one score card every judged answer is drawn with.
        var judged = shown.Where(pair => pair.Answer is { Judgment.Length: > 0 }).ToArray();
        if (judged.Length > 0)
            inner.Children.Add(AuthorLine($"Judgment #{number}",
                view.TrialAnswer is null
                    ? string.Join(" · ", own.Select(result => string.Create(CultureInfo.InvariantCulture, $"{result.Memory} {result.Score:0.0} · {WorstOffenders.PassScoresLine(result)} · LongMemEval {result.Passed} of {result.Judged} passed")))
                    : judged[0].Answer!.Judgment,
                $"{path}/judgment", view.Dark, () =>
                {
                    var cards = new StackPanel { Spacing = 6 };
                    foreach (var (memory, answer) in judged)
                    {
                        if (judged.Length > 1)
                        {
                            var name = AuthorText(memory, StyleSizes.Body, AuthorHeadingColor, selectable: false);
                            name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                            cards.Children.Add(name);
                        }
                        cards.Children.Add(AuthorScoreCard(answer!));
                    }
                    return cards;
                }, twoLines: true, titleSize: innerSize));
        return AuthorQuestionBox(blocks, inner, view.Dark);
    }

    // A question's line with its Response and Judgment inside one box under it, edged in the shade of what holds it, with room before the next;
    // a line with nothing under it is not edged, keeping only its gap for its badge.
    private static FrameworkElement AuthorQuestionBox(StackPanel blocks, StackPanel inner, bool dark)
    {
        if (inner.Children.Count == 0)
            return blocks;
        blocks.Children.Add(inner);
        return new Border
        {
            BorderBrush = new SolidColorBrush(dark ? AuthorBorderColor : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 6, 6, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = blocks
        };
    }

    // A question in pieces of plain text to read elsewhere: its line with the expected answer, each session and its turns in full, the Response and
    // the judge's line and reasons; Copy All joins them.
    private static IReadOnlyList<(string Name, string Text)> QuestionPieces(EvaluationBox question, int questionNumber, RunAnswer? answer)
    {
        var pieces = new List<(string Name, string Text)> { ("Question", $"Question #{questionNumber.ToString(CultureInfo.InvariantCulture)}: {question.Detail}") };
        foreach (var session in question.Children)
        {
            var text = new System.Text.StringBuilder().Append(AuthorSessionName(session)).Append(": ").AppendLine(session.Detail);
            foreach (var conversation in session.Children)
                foreach (var turn in conversation.Children)
                    text.AppendLine(turn.Detail);
            pieces.Add((AuthorSessionName(session), text.ToString().TrimEnd()));
        }
        // Every session together, after the question.
        if (question.Children.Count > 1)
            pieces.Insert(1, ("All Sessions", string.Join("\n\n", pieces.Skip(1).Select(piece => piece.Text))));
        if (answer is not null)
        {
            pieces.Add(("Response", $"Response ({answer.MemoryLabel}): {MarkdownPlainText.Strip(answer.Response)}"));
            if (answer.Judgment.Length > 0)
                pieces.Add(("Judgment", $"Judgment: {answer.Judgment}\n{answer.JudgmentDetail}".TrimEnd()));
        }
        return pieces;
    }

    // The answer a memory's lowest score came from: its answer to this question in the pass the result names.
    private static RunAnswer? LowestAnswerOf(AuthorRun? run, int questionNumber, QuestionResult result)
    {
        if (run is null)
            return null;
        var answers = run.Questions.FirstOrDefault(candidate => candidate.Number == questionNumber)?.Answers ?? [];
        return answers.Where(answer => answer.MemoryLabel == result.Memory)
            .FirstOrDefault(answer => Math.Max(1, run.Run.Trials.FirstOrDefault(trial => trial.TrialId == answer.TrialId)?.RunNumber ?? 1) == result.LowestPass);
    }

    // The one way a question's line is drawn, in Questions, in the challenge and under a trial: "Q005: Which bike…" with the expected answer smaller
    // under it, what it reports at its right and its badge off its corner; only what it opens to differs.
    private FrameworkElement AuthorQuestionRow(EvaluationBox question, int questionNumber, string path, Func<UIElement> inside, UIElement? trailing, Controls.StatusBadge? badge, bool dark = false, double titleSize = 12, bool openInOwnColour = false)
    {
        const string expectedMark = " · Expected Answer: ";
        int cut = question.Detail.IndexOf(expectedMark, StringComparison.Ordinal);
        string asks = cut >= 0 ? question.Detail[..cut] : question.Detail;
        string expected = cut >= 0 ? "Expected: " + question.Detail[(cut + expectedMark.Length)..] : string.Empty;
        // "Question #5"
        return AuthorLine($"Question #{questionNumber.ToString(CultureInfo.InvariantCulture)}: {asks}", expected, path, dark, inside, trailing, twoLines: expected.Length > 0, badge: badge, titleSize: titleSize, openInOwnColour: openInOwnColour);
    }

    // A question's badge, read from every answer the run holds for it as a pass's is from its trials; none on a finished run that never asked it.
    private static Controls.StatusBadge? QuestionBadge(AuthorRun? run, int questionNumber)
    {
        if (run is null)
            return null;
        var answers = run.Questions.FirstOrDefault(candidate => candidate.Number == questionNumber)?.Answers ?? [];
        if (answers.Count == 0)
            return TrialStatuses.IsFinished(run.Run.Status) ? null : StatusBadgeFor(null);
        var states = answers.Select(answer => Controls.TrialBadges.State(answer.Status)).ToArray();
        return BadgeFor(Controls.BadgeRollup.Parent(states), Controls.TrialBadges.ParentText(states));
    }

    // A question's sessions beside the graph its turns made in the trial's memory: the loaded ones under the Question, and the asked one, with its
    // wait and Eve's response, under the Response.
    private FrameworkElement AuthorQuestionHistory(EvaluationCard card, EvaluationBox question, int number, TrialRow? trial, AuthorRun? run, string path, bool askedOnly, string? response = null, bool light = false)
    {
        var panel = new StackPanel { Spacing = 8 };
        TrialMemory? memory = null;
        bool remembers = trial is not null && trial.MemoryType == EvaluationWords.MemoryType(MemoryParameter.Persistent);
        if (remembers
            && run?.Questions.FirstOrDefault(candidate => candidate.Number == number)?.QuestionId is { Length: > 0 } questionId)
        {
            string userId = LongMemEvalHistory.UserIdFor(trial!.TrialId, questionId);
            if (!_authorMemory.TryGetValue(userId, out memory))
            {
                // Read while the trial still plays, the memory is read again once it has finished, so no turn is missing for having landed later.
                if (!TrialStatuses.IsFinished(trial.Status))
                    _authorMemoryReadWhilePlaying[userId] = trial.TrialId;
                _ = ReadAuthorMemoryAsync(card, userId);
            }
        }
        string word = _authorSearch.GetValueOrDefault(path, string.Empty);
        // No line for its type and how many sessions.
        var shownSessions = question with { Children = question.Children.Where(session => session.Detail.EndsWith(EvaluationStructure.AskedSession, StringComparison.Ordinal) == askedOnly).ToArray() };
        string? wait = askedOnly && shownSessions.Children.Count > 0
            ? TrialLines.WaitLine(trial is null || run is null ? [] : run.StepsOf(trial.TrialId), number, card.Evaluation.Benchmark?.PauseSeconds)
            : null;
        // The question's turn is a Prompt and Eve's Response, as the evaluation's words name a turn; the response is the same trial's as the graph.
        response ??= askedOnly && trial is not null ? run?.Questions.FirstOrDefault(candidate => candidate.Number == number)?.Answers.FirstOrDefault(answer => answer.TrialId == trial.TrialId)?.Response : null;
        // The filter sits above the sessions at the right, there only while the question is expanded, with how many turns hold the word.
        if (!askedOnly)
        {
            var search = AuthorHistorySearch(card, path);
            var filter = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            if (word.Length > 0)
            {
                int matches = HistorySearch.Matching(shownSessions, word);
                var count = AuthorText(HistorySearch.MatchesLine(matches, word), StyleSizes.Body, light ? AuthorDetailColor : AuthorDarkDetailColor, selectable: false);
                count.VerticalAlignment = VerticalAlignment.Center;
                filter.Children.Add(count);
            }
            filter.Children.Add(search);
            panel.Children.Add(filter);
        }
        panel.Children.Add(AuthorNested(shownSessions, memory, path, () => DrawAuthorDetail(card), remembers, word, wait, response, light, filtered: !askedOnly));
        return panel;
    }

    // A word looked for in a question's history and its graph: the sessions and turns that do not hold it are hidden.
    private AutoSuggestBox AuthorHistorySearch(EvaluationCard card, string path)
    {
        var search = new AutoSuggestBox { PlaceholderText = "Filter by a word, such as gamepad", QueryIcon = new SymbolIcon(Symbol.Find), Text = _authorSearch.GetValueOrDefault(path, string.Empty), Width = 240, FontSize = StyleSizes.Body, VerticalAlignment = VerticalAlignment.Center };
        search.Tapped += (_, args) => args.Handled = true;
        search.QuerySubmitted += (_, args) =>
        {
            _authorSearch[path] = args.QueryText.Trim();
            DrawAuthorDetail(card);
        };
        return search;
    }
}
