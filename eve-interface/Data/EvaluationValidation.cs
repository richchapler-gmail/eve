using System;
using System.Collections.Generic;
using System.Linq;

namespace eve.Data;

// What stops an evaluation being saved, as sentences the editor shows; an empty list means it can be saved.
// The category never constrains the steps: a control evaluation may question for a fact, because what makes it a control is that memory cannot hold the answer, not that it asks nothing.
public static class EvaluationValidation
{
    // Families, when given, are the catalog's; an evaluation naming a family the catalog has dropped is refused rather than run on a guess.
    public static IReadOnlyList<string> Problems(Evaluation evaluation, IReadOnlyCollection<string>? families = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var tidy = EvaluationJson.Tidy(evaluation);
        var problems = new List<string>();

        if (tidy.Id.Length == 0)
            problems.Add("The evaluation needs an id.");

        if (tidy.Name.Length == 0)
            problems.Add("The evaluation needs a name.");

        if (tidy.Model.Length == 0)
            problems.Add("The evaluation needs a model.");
        else if (families is not null && !families.Contains(tidy.Model, StringComparer.OrdinalIgnoreCase))
            problems.Add($"\"{tidy.Model}\" is not a model family in the catalog.");
        if (tidy.JudgeModel is { Length: > 0 } judge && families is not null && !families.Contains(judge, StringComparer.OrdinalIgnoreCase))
            problems.Add($"The judge \"{judge}\" is not a model family in the catalog.");

        if (tidy.Runs < 1)
            problems.Add("Passes must be 1 or more.");

        if (tidy.CostCapUsd is decimal costCap && costCap <= 0m)
            problems.Add("The cost cap must be more than $0, or left blank for none.");

        if (tidy.TimeCapMinutes is <= 0)
            problems.Add("The time cap must be more than 0 minutes, or left blank for none.");

        // A benchmark evaluation's questions are the benchmark's, so it carries question ids and no steps.
        if (tidy.Benchmark is { } benchmark)
        {
            if (benchmark.QuestionIds.Count == 0)
                problems.Add("The evaluation names a benchmark but no questions from it.");
            if (tidy.Steps.Count > 0)
                problems.Add("The evaluation names benchmark questions and steps; it asks one or the other.");
            return problems;
        }

        if (tidy.Steps.Count == 0)
        {
            problems.Add("The evaluation has no steps, so there is nothing to play.");
            return problems;
        }

        // A purge empties memory before anything is said, so the rule reads the first step after any purge.
        var opening = tidy.Steps.SkipWhile(step => step.Kind == EvaluationStepKind.Purge).FirstOrDefault();
        if (opening?.Kind is not (EvaluationStepKind.Prompt or EvaluationStepKind.NewConversation))
            problems.Add("The first step after any purge must be a prompt or a new conversation, because nothing said yet means there is nothing to test.");

        for (int index = 0; index < tidy.Steps.Count; index++)
            problems.AddRange(StepProblems(tidy.Steps[index], index + 1));

        return problems;
    }

    private static IEnumerable<string> StepProblems(EvaluationStep step, int number)
    {
        switch (step.Kind)
        {
            case EvaluationStepKind.Prompt when step.Text is null:
                yield return $"Step {number} is a prompt with no text.";
                break;

            case EvaluationStepKind.Question:
                if (step.Text is null)
                    yield return $"Step {number} is a question with no question.";
                if (step.ExpectedAnswer is null)
                    yield return $"Step {number} is a question with no expected answer, so it cannot be scored.";
                if (step.Scoring is null)
                    yield return $"Step {number} is a question with no scoring rule.";
                if (step.Scoring == QuestionScoring.Contains && step.MustContain is null)
                    yield return $"Step {number} is scored by contains but names no terms the answer must contain.";
                if (step.Scoring == QuestionScoring.Rubric && step.Rubric is null)
                    yield return $"Step {number} is scored by rubric but has no rubric.";
                if (step.FollowUp is not null && step.FollowUpMaxTries is not >= 1)
                    yield return $"Step {number} has a follow-up, so it needs 1 or more tries.";
                break;

            case EvaluationStepKind.Wait when step.WaitFor <= TimeSpan.Zero:
                yield return $"Step {number} waits, so it needs more than 0 minutes.";
                break;

            case EvaluationStepKind.SwitchChannel when step.Channel is null:
                yield return $"Step {number} switches channel but names no channel.";
                break;
        }
    }
}
