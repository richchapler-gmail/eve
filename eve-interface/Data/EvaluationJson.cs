using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using ThreadModes = eve.Providers.ThreadModes;

namespace eve.Data;

// The one JSON shape of an evaluation, written and read here only, because it is quoted in the dissertation and stored in Evaluations.
// camelCase names and enum values, declared order, and nothing written that a step's kind does not use.
public static class EvaluationJson
{
    private static readonly JsonSerializerOptions Compact = Options(indented: false);
    private static readonly JsonSerializerOptions Indented = Options(indented: true);

    private static JsonSerializerOptions Options(bool indented) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = indented,
        // Apostrophes and dashes stay as typed, because the text is read by people; it is never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    // Compact for the Evaluations row, indented to read; both are the tidied evaluation, so they differ only in whitespace.
    public static string Write(Evaluation evaluation, bool indented = false)
        => JsonSerializer.Serialize(Tidy(evaluation), indented ? Indented : Compact);

    // Raw JSON's text: the evaluation indented, without version, savedAt and savedBy, because ReadPasted drops them and showing them editable would mislead.
    public static string WriteEditable(Evaluation evaluation)
    {
        var node = JsonSerializer.SerializeToNode(Tidy(evaluation), Indented)!.AsObject();
        node.Remove("version");
        node.Remove("savedAt");
        node.Remove("savedBy");
        return node.ToJsonString(Indented);
    }

    // What an evaluation says, without the version and save stamp the table adds, so two saves of the same wording compare equal.
    public static string Content(Evaluation evaluation)
        => Write(evaluation with { Version = 0, SavedAt = default, SavedBy = string.Empty });

    // Throws JsonException on text that is not an evaluation, so a reader can name the row it could not read.
    public static Evaluation Read(string json)
        => Tidy(JsonSerializer.Deserialize<Evaluation>(json, Compact)
            ?? throw new JsonException("The text is JSON null, not an evaluation."));

    // Blank optionals become absent and each step keeps only its kind's fields, so a kind changed in the editor leaves nothing behind.
    public static Evaluation Tidy(Evaluation evaluation) => evaluation with
    {
        Id = evaluation.Id?.Trim() ?? string.Empty,
        Name = evaluation.Name?.Trim() ?? string.Empty,
        Description = Optional(evaluation.Description),
        Model = evaluation.Model?.Trim() ?? string.Empty,
        JudgeModel = Optional(evaluation.JudgeModel),
        Source = Optional(evaluation.Source),
        SavedBy = evaluation.SavedBy?.Trim() ?? string.Empty,
        Steps = (evaluation.Steps ?? []).Select(Tidy).ToArray(),
        // Unthreaded is written as nothing, so every evaluation saved before threads keeps its exact JSON.
        Thread = ThreadModes.IsThreaded(evaluation.Thread) ? ThreadModes.Threaded : null,
        Benchmark = evaluation.Benchmark is { } benchmark
            ? benchmark with
            {
                Name = benchmark.Name?.Trim() ?? string.Empty,
                Flavor = benchmark.Flavor?.Trim() ?? string.Empty,
                Revision = benchmark.Revision?.Trim() ?? string.Empty,
                QuestionIds = (benchmark.QuestionIds ?? []).Select(id => id?.Trim() ?? string.Empty).Where(id => id.Length > 0).ToArray(),
                QuestionSetVersion = Optional(benchmark.QuestionSetVersion),
                PauseSeconds = benchmark.PauseSeconds is > 0 ? benchmark.PauseSeconds : null
            }
            : null,
        Trials = evaluation.Trials is { Count: > 0 } trials ? EvaluationTrials.Ordered(trials) : null
    };

    public static EvaluationStep Tidy(EvaluationStep step) => step.Kind switch
    {
        EvaluationStepKind.Prompt => new EvaluationStep { Kind = step.Kind, Text = Optional(step.Text) },
        EvaluationStepKind.Question => TidyQuestion(step),
        EvaluationStepKind.Wait => new EvaluationStep { Kind = step.Kind, Minutes = step.Minutes },
        EvaluationStepKind.SwitchChannel => new EvaluationStep { Kind = step.Kind, Channel = step.Channel },
        _ => new EvaluationStep { Kind = step.Kind }
    };

    private static EvaluationStep TidyQuestion(EvaluationStep step)
    {
        string? followUp = Optional(step.FollowUp);
        var terms = (step.MustContain ?? []).Select(term => term?.Trim() ?? string.Empty).Where(term => term.Length > 0).ToArray();

        return new EvaluationStep
        {
            Kind = EvaluationStepKind.Question,
            Text = Optional(step.Text),
            ExpectedAnswer = Optional(step.ExpectedAnswer),
            Scoring = step.Scoring,
            MustContain = step.Scoring == QuestionScoring.Contains && terms.Length > 0 ? terms : null,
            Rubric = step.Scoring == QuestionScoring.Rubric ? Optional(step.Rubric) : null,
            FollowUp = followUp,
            FollowUpMaxTries = followUp is null ? null : step.FollowUpMaxTries
        };
    }

    private static string? Optional(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // Raw JSON's Apply reads with this. Version, savedAt and savedBy are the table's to set, so they are dropped before reading; an evaluation with no id gets a new one.
    // A problem is one sentence naming what is wrong, because the owner reads it in the Raw JSON dialog and fixes the text there.
    public static PastedEvaluation ReadPasted(string? text)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return PastedEvaluation.Refused("There is no evaluation to apply: the box is empty.");

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            if (ShapeProblem(document.RootElement) is string shapeProblem)
                return PastedEvaluation.Refused(shapeProblem);
        }
        catch (JsonException exception)
        {
            return PastedEvaluation.Refused($"The text is not valid JSON (line {(exception.LineNumber ?? 0) + 1}, position {(exception.BytePositionInLine ?? 0) + 1}): {ReaderReason(exception)}");
        }

        Evaluation? read;
        try
        {
            var node = JsonNode.Parse(trimmed)!.AsObject();
            node.Remove("version");
            node.Remove("savedAt");
            node.Remove("savedBy");
            read = node.Deserialize<Evaluation>(Compact);
        }
        catch (JsonException exception)
        {
            return PastedEvaluation.Refused(FieldProblem(exception.Path));
        }
        catch (ArgumentException)
        {
            return PastedEvaluation.Refused("The evaluation names the same field more than once.");
        }

        if (read is null)
            return PastedEvaluation.Refused("The text is JSON null, not an evaluation.");

        var tidy = Tidy(read);
        return new PastedEvaluation(tidy with
        {
            Id = tidy.Id.Length == 0 ? Evaluation.NewId() : tidy.Id,
            Version = 0,
            SavedAt = default,
            SavedBy = string.Empty
        }, null);
    }

    // The choices are checked here rather than left to the reader, whose message names a .NET type instead of the value that was wrong.
    private static string? ShapeProblem(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return $"The text is a JSON {Word(root.ValueKind)}, not an evaluation; an evaluation is one object in braces.";

        string? problem = ChoiceProblem<EvaluationCategory>(root, "category", "The evaluation", required: false, nullable: false)
            ?? ChoiceProblem<MemoryParameter>(root, "memoryType", "The evaluation", required: false, nullable: false);
        if (problem is not null)
            return problem;

        if (!root.TryGetProperty("steps", out var steps) || steps.ValueKind == JsonValueKind.Null)
            return null;

        if (steps.ValueKind != JsonValueKind.Array)
            return $"The evaluation's steps are a JSON {Word(steps.ValueKind)}; they must be a list in square brackets.";

        int number = 0;
        foreach (var step in steps.EnumerateArray())
        {
            number++;
            string subject = $"Step {number}";
            if (step.ValueKind != JsonValueKind.Object)
                return $"{subject} is a JSON {Word(step.ValueKind)}; each step must be an object in braces.";

            problem = ChoiceProblem<EvaluationStepKind>(step, "kind", subject, required: true, nullable: false, notWritten: [nameof(EvaluationStepKind.LoadHistory), nameof(EvaluationStepKind.Judge)])
                ?? ChoiceProblem<QuestionScoring>(step, "scoring", subject, required: false, nullable: true)
                ?? ChoiceProblem<EvaluationChannel>(step, "channel", subject, required: false, nullable: true);
            if (problem is not null)
                return problem;
        }

        return null;
    }

    // A choice in notWritten is one the app builds and never saves, such as Load history, so a pasted evaluation may not name it.
    private static string? ChoiceProblem<TChoice>(JsonElement owner, string property, string subject, bool required, bool nullable, IReadOnlyCollection<string>? notWritten = null)
        where TChoice : struct, Enum
    {
        if (!owner.TryGetProperty(property, out var value))
            return required ? $"{subject} has no {property}." : null;

        if (value.ValueKind == JsonValueKind.Null && nullable)
            return null;

        string[] names = Enum.GetNames<TChoice>().Where(name => notWritten?.Contains(name) != true).ToArray();
        if (value.ValueKind == JsonValueKind.String && names.Any(name => string.Equals(name, value.GetString(), StringComparison.OrdinalIgnoreCase)))
            return null;

        string choices = string.Join(", ", names.Select(JsonNamingPolicy.CamelCase.ConvertName));
        return $"{subject} has {property} {value.GetRawText()}, which is not one of: {choices}.";
    }

    // The reader's own sentence, without the line and byte position the caller has already given in words.
    private static string ReaderReason(JsonException exception)
    {
        string message = exception.Message;
        int cut = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
        int path = message.IndexOf(" Path:", StringComparison.Ordinal);
        if (path >= 0 && (cut < 0 || path < cut))
            cut = path;
        return (cut >= 0 ? message[..cut] : message).Trim();
    }

    // "$.steps[1].minutes" reads as "step 2's minutes", so the sentence points at the field as the owner
    // sees it.
    private static string FieldProblem(string? path)
    {
        string field = (path ?? string.Empty).TrimStart('$').TrimStart('.');
        if (field.Length == 0)
            return "The text could not be read as an evaluation.";

        var step = Regex.Match(field, @"^steps\[(\d+)\]\.?(.*)$");
        if (step.Success)
        {
            int number = int.Parse(step.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1;
            field = step.Groups[2].Value.Length == 0 ? $"step {number}" : $"step {number}'s {step.Groups[2].Value}";
        }

        return $"The value of {field} is not the kind of value that field holds.";
    }

    private static string Word(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Array => "list",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "true or false",
        JsonValueKind.Null => "null",
        _ => "value"
    };
}

// What Raw JSON's Apply loads, or the sentence saying why it could not; exactly one of the two is set.
public sealed record PastedEvaluation(Evaluation? Evaluation, string? Problem)
{
    public static PastedEvaluation Refused(string problem) => new(null, problem);
}
