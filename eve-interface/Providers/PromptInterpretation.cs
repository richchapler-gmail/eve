using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace maas.Providers;

// The parts of a prompt worth asking the graph about: step 2 of Enrich, as the clients receive it.
// The name is the corpus's, not the stage's, so the history it belongs to is not split; the parsing lives in eve-functions/Functions/EnrichPrompt.cs.
public sealed record PromptInterpretation(
    string? Summary,
    string? Intent,
    string? GenericInterpretation,
    string[]? Topics,
    string[]? Entities,
    string[]? SearchCues,
    bool NeedsPriorMemory,
    string? Confidence)
{
    // The `parts` object out of Enrich's result, read field by field.
    // A missing field reads as null or empty; a missing `parts` object means the stage did not run and the caller has already branched on it.
    public static PromptInterpretation FromParts(JsonElement parts)
    {
        if (parts.ValueKind != JsonValueKind.Object)
            return Empty;

        return new PromptInterpretation(
            GetString(parts, "summary"),
            GetString(parts, "intent"),
            GetString(parts, "genericInterpretation"),
            GetStringArray(parts, "topics"),
            GetStringArray(parts, "entities"),
            GetStringArray(parts, "searchCues"),
            GetBool(parts, "needsPriorMemory"),
            GetString(parts, "confidence"));
    }

    private static string? GetString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => value.ToString(),
            _ => value.ToString()
        };
    }

    private static string[] GetStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];

        return value.EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!.Trim())
            .ToArray();
    }

    private static bool GetBool(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static PromptInterpretation Empty { get; } = new(null, null, null, [], [], [], false, "low");

    public IReadOnlyList<string> GetRecallCues()
    {
        return (SearchCues ?? [])
            .Concat(Topics ?? [])
            .Concat(Entities ?? [])
            .Append(GenericInterpretation ?? string.Empty)
            .Append(Intent ?? string.Empty)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray();
    }
}
