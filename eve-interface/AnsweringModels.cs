using System;
using System.Collections.Generic;

namespace maas;

// No model is compiled in: a seat names a family in deploy-manifest.json's models, and the baseline is the catalog's default family's newest model.
// See eve-documentation/DECISIONS.md#decision-the-model-catalog-declares-the-choices-and-their-prices.
public static class AnsweringModels
{
    // Whether a model call ran on the baseline or on something chosen instead, in the same two words the
    // TurnConfigurations row uses, so the desktop and the table cannot describe one turn differently.
    public const string BaselineSource = "baseline";

    public const string OverrideSource = "override";

    // baselineModel is the default family's resolved id at the time, handed in because the function app does not read the manifest.
    public static string SourceOf(string? modelId, string? baselineModel)
        => string.IsNullOrWhiteSpace(modelId) || string.Equals(modelId.Trim(), baselineModel?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? BaselineSource
            : OverrideSource;
}

// One offered seat: the value stored for it (a family, or an id outside the catalog), the exact id it resolves to now, the name a person reads, and the line beneath it.
public sealed record AnsweringModel(string StoredValue, string ModelId, string DisplayName, string Note);

// The model calls Configure can seat: Submit runs on each turn and Judge grades benchmark answers.
// Each is also the suffix of the settings key the choice is remembered under.
public static class ModelCalls
{
    public const string Submit = "submit";

    // The seat ResponseJudge grades benchmark answers on; it travels with each trial queued, so a trial records the judge it was graded by.
    public const string Judge = "judge";

    public static IReadOnlyList<string> All { get; } = [Submit, Judge];

    public static IReadOnlyList<string> PerTurn { get; } = [Submit];

    public static string HeaderFor(string call) => call switch
    {
        Submit => "Submit",
        Judge => "Judge",
        _ => throw new ArgumentOutOfRangeException(nameof(call), call, "That is not one of the model calls."),
    };
}
