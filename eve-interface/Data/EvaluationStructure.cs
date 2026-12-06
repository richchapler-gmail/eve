using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace eve.Data;

// One box of an evaluation as Author shows it: its level's word, what it is called, a line saying what it holds, and the boxes inside it.
public sealed record EvaluationBox(string Level, string Heading, string Detail, IReadOnlyList<EvaluationBox> Children)
{
    // What a box is about, beyond its line, shown small only once it is expanded, such as a question's type and its sessions.
    public string About { get; init; } = string.Empty;

    // A loaded session's date, so a turn in it can be matched to the time it was recorded at.
    public DateTimeOffset? At { get; init; }
}

// An evaluation as the nesting the dissertation names: Evaluation, Trials, Questions, Sessions, Conversations, Turns.
// eve-documentation/DECISIONS.md#decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer
public static class EvaluationStructure
{
    // How the session that asks a benchmark's question ends its line, so the page can set the wait before it.
    public const string AskedSession = " · asked";

    public const string EvaluationLevel = "Evaluation";
    public const string TrialLevel = "Trial";
    public const string QuestionLevel = "Question";
    public const string SessionLevel = "Session";
    public const string ConversationLevel = "Conversation";
    public const string TurnLevel = "Turn";

    // Every trial asks the same questions, so the questions are built once and shared by each trial's box;
    // a benchmark evaluation's questions are read from the benchmark and passed in, the others are built from the steps.
    public static EvaluationBox Build(Evaluation evaluation, IReadOnlyList<MemoryParameter> memoryParameters, IReadOnlyList<EvaluationBox>? benchmarkQuestions = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        ArgumentNullException.ThrowIfNull(memoryParameters);

        var questions = benchmarkQuestions ?? BuildQuestions(evaluation.Steps);
        string played = HowPlayed(evaluation, questions.Count);

        var trials = memoryParameters
            .Select((memory, index) => new EvaluationBox(
                TrialLevel,
                $"Trial {Number(index + 1)}",
                $"Memory: {EvaluationWords.MemoryShortName(memory)} · {played}",
                questions))
            .ToArray();

        string name = string.IsNullOrWhiteSpace(evaluation.Name) ? evaluation.Id : evaluation.Name;
        return new EvaluationBox(EvaluationLevel, name, $"{Count(trials.Length, "trial")} · {Count(questions.Count, "question")} each", trials);
    }

    // How a trial plays, after its memory: thread, model, and where its questions come from, which is part of what the trial is. Given a run's own
    // snapshot, a benchmark's count is the questions that run played, a contested one left out at Play not counted.
    public static string HowPlayed(Evaluation evaluation, int writtenQuestions)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        string thread = string.Equals(evaluation.Thread, "Threaded", StringComparison.Ordinal) ? "Threaded" : "Unthreaded";
        string model = string.IsNullOrWhiteSpace(evaluation.Model) ? "no model" : evaluation.Model;
        string source = evaluation.Benchmark is { } benchmark
            ? $"Questions: {benchmark.Name} {benchmark.Flavor}, {Count(benchmark.QuestionIds.Count, "question")}, revision {Short(benchmark.Revision)}"
            : $"Questions: {Count(writtenQuestions, "question")} written in the evaluation";
        string recall = evaluation.Recall.Words();
        return $"Thread: {thread} · Model: {model} · {source}" + (recall.Length > 0 ? " · " + recall : string.Empty);
    }

    // Each question holds every turn said before it, in the sessions and conversations they were said in, ending with the question itself,
    // because that is the history it is asked after; prompts and earlier questions are turns, and New session and New conversation are the boundaries.
    public static IReadOnlyList<EvaluationBox> BuildQuestions(IReadOnlyList<EvaluationStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var questions = new List<EvaluationBox>();
        for (int index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (step.Kind != EvaluationStepKind.Question)
                continue;

            var sessions = Sessions(steps.Take(index + 1).ToArray());
            string expected = string.IsNullOrWhiteSpace(step.ExpectedAnswer) ? "no expected answer" : $"Expected Answer: {step.ExpectedAnswer}";
            questions.Add(new EvaluationBox(
                QuestionLevel,
                $"Question {Number(questions.Count + 1)}",
                $"{Text(step)} · {expected}",
                sessions) { About = Count(sessions.Count, "session") });
        }

        return questions;
    }

    // LongMemEval's questions as boxes, in the evaluation's order: each history session dated as the benchmark dates it, one conversation of the
    // benchmark's own user and assistant turns, then a last session holding the question, asked on its question date.
    // eve-documentation/DECISIONS.md#decision-longmemeval-is-played-as-its-studies-play-it
    public static IReadOnlyList<EvaluationBox> BenchmarkQuestions(
        IReadOnlyList<string> questionIds,
        IReadOnlyList<LongMemEvalQuestion> questions,
        IReadOnlyDictionary<string, IReadOnlyList<LongMemEvalTurn>> turnsBySession)
    {
        ArgumentNullException.ThrowIfNull(questionIds);
        ArgumentNullException.ThrowIfNull(questions);
        ArgumentNullException.ThrowIfNull(turnsBySession);

        var byId = questions.GroupBy(question => question.QuestionId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var boxes = new List<EvaluationBox>();
        foreach (string id in questionIds)
        {
            string heading = $"Question {Number(boxes.Count + 1)}";
            if (!byId.TryGetValue(id, out var question))
            {
                boxes.Add(new EvaluationBox(QuestionLevel, heading, $"{id} · not loaded; import its set on Data, Benchmarks", []));
                continue;
            }

            var sessions = new List<EvaluationBox>();
            for (int index = 0; index < question.SessionKeys.Count; index++)
            {
                var turns = turnsBySession.TryGetValue(question.SessionKeys[index], out var found) ? found : [];
                var turnBoxes = turns.Select((turn, turnIndex) => new EvaluationBox(
                    TurnLevel,
                    $"Turn {Number(turnIndex + 1)}",
                    (string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase) ? "User: " : "Assistant: ") + turn.Content,
                    [])).ToArray();
                string date = index < question.SessionDates.Count ? question.SessionDates[index] : "undated";
                // The history is loaded into memory as the benchmark gives it, not said to Eve; only the question is asked.
                sessions.Add(new EvaluationBox(SessionLevel, $"Session {Number(index + 1)}", $"{date} · loaded into memory",
                    [new EvaluationBox(ConversationLevel, "Conversation 1", turns.Count == 0 ? "turns not read" : Count(turns.Count, "turn"), turnBoxes)])
                { At = LongMemEvalHistory.ParseDate(date) });
            }

            sessions.Add(new EvaluationBox(SessionLevel, $"Session {Number(sessions.Count + 1)}", $"{question.QuestionDate}{AskedSession}",
                [new EvaluationBox(ConversationLevel, "Conversation 1", "1 turn",
                    [new EvaluationBox(TurnLevel, "Turn 1", "Prompt (the question): " + question.Question, [])])]));

            boxes.Add(new EvaluationBox(QuestionLevel, heading,
                $"{question.Question} · Expected Answer: {question.Answer}",
                sessions) { About = $"{LongMemEvalWords.TypeLabel(question)} · {Count(sessions.Count, "session")}" });
        }

        return boxes;
    }

    private static IReadOnlyList<EvaluationBox> Sessions(IReadOnlyList<EvaluationStep> steps)
    {
        var sessions = new List<List<List<EvaluationStep>>> { new() { new() } };
        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case EvaluationStepKind.NewSession:
                    sessions.Add([[]]);
                    break;
                case EvaluationStepKind.NewConversation:
                    sessions[^1].Add([]);
                    break;
                case EvaluationStepKind.Prompt or EvaluationStepKind.Question:
                    sessions[^1][^1].Add(step);
                    break;
            }
        }

        // A boundary with nothing said after it, or before the first turn, holds no turn and draws no box.
        return sessions
            .Select(conversations => conversations.Where(turns => turns.Count > 0).ToArray())
            .Where(conversations => conversations.Length > 0)
            .Select((conversations, sessionIndex) =>
            {
                var conversationBoxes = conversations
                    .Select((turns, conversationIndex) => new EvaluationBox(
                        ConversationLevel,
                        $"Conversation {Number(conversationIndex + 1)}",
                        Count(turns.Count, "turn"),
                        turns.Select((turn, turnIndex) => new EvaluationBox(
                            TurnLevel,
                            $"Turn {Number(turnIndex + 1)}",
                            (turn.Kind == EvaluationStepKind.Question ? "Prompt (the question): " : "Prompt: ") + Text(turn),
                            [])).ToArray()))
                    .ToArray();
                return new EvaluationBox(SessionLevel, $"Session {Number(sessionIndex + 1)}", Count(conversationBoxes.Length, "conversation"), conversationBoxes);
            })
            .ToArray();
    }

    private static string Text(EvaluationStep step) => string.IsNullOrWhiteSpace(step.Text) ? "(no text)" : step.Text.Trim();

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    // A revision is a forty-character hash; its first seven say which one, as git shows it.
    private static string Short(string revision)
        => string.IsNullOrWhiteSpace(revision) ? "unknown" : revision.Length <= 7 ? revision : revision[..7];

    private static string Count(int value, string noun) => $"{Number(value)} {noun}{(value == 1 ? string.Empty : "s")}";
}
