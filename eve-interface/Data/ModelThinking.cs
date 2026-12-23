using System;
using System.Collections.Generic;

namespace maas.Data;

// Whether a model call may reason before it answers, and what each model takes to stop it: platform-each-model-turns-thinking-off-its-own-way.
// In Data so Configure and fnGenerate read one set of names.
public static class ModelThinking
{
    // The wire values. Empty is the model's own default, which on every model in the catalog is to think.
    public const string On = "on";
    public const string Off = "off";
    public const string ModelDefault = "";
    // Thinking left on at the lowest effort, which every current model takes; not a stored setting, only a call's own choice.
    public const string Low = "low";

    public static bool IsAllowed(string? value)
        => value is not null && (Normalize(value) is On or Off);

    private static readonly ThinkingRequest LowEffort = new(null, "low", "effort low");

    // The one stored form; anything that is not on or off is the model's default.
    public static string Normalize(string? value)
        => (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            On => On,
            Off => Off,
            Low => Low,
            _ => ModelDefault,
        };

    public static string Refusal(string? value)
        => $"Thinking is \"{On}\" or \"{Off}\"; \"{value?.Trim() ?? string.Empty}\" was not saved.";

    // Each model's off switch as Anthropic documents it; a model not listed is sent nothing, because the wrong switch is a 400 and a dead turn.
    private static readonly IReadOnlyList<(string Prefix, ThinkingRequest Off)> OffByModel =
    [
        ("claude-sonnet-5-5", new ThinkingRequest("between_tools", null, "thinking between_tools")),
        ("claude-haiku-5-5", new ThinkingRequest("disabled", null, "thinking disabled")),
        // Opus 5.5 refuses every off switch, so off is its lowest effort.
        ("claude-opus-5-5", new ThinkingRequest(null, "low", "effort low; this model cannot turn thinking off")),
        // The 5.6 models always think and refuse between_tools, so off is their lowest effort too.
        ("claude-opus-5-6", new ThinkingRequest(null, "low", "effort low; this model cannot turn thinking off")),
        ("claude-sonnet-5-6", new ThinkingRequest(null, "low", "effort low; this model cannot turn thinking off")),
    ];

    // What a request for this model carries for the setting: nothing for on or the default, the lowest effort for low, the model's own switch for off.
    public static ThinkingRequest RequestFor(string? model, string? thinking)
    {
        string normalized = Normalize(thinking);
        if (normalized == Low)
            return LowEffort;
        if (normalized != Off)
            return ThinkingRequest.Nothing;

        string id = (model ?? string.Empty).Trim();

        foreach (var (prefix, off) in OffByModel)
        {
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return off;
        }

        return ThinkingRequest.Nothing with { Sent = "nothing; no off switch is known for this model" };
    }
}

// The request fields one model call carries for thinking: ThinkingType for the thinking block, Effort for output_config, and Sent saying which in words.
public sealed record ThinkingRequest(string? ThinkingType, string? Effort, string Sent)
{
    public static readonly ThinkingRequest Nothing = new(null, null, "the model's default");
}
