using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace maas.Data;

// The transcript approach's section, projected from the storage record at the boundary so this file stays linkable and independent of the query schema.
// The timestamp is injected; score, conversation id and interpretation key stay in the trace only, because injecting them would confound the comparison.
public sealed record TranscriptSource(
    DateTimeOffset Timestamp,
    string ConversationId,
    string Role,
    string Text,
    string InterpretationKey,
    double Score);

// Renders recalled turns as the block injected into the transcript arm's prompt, without an evaluator summary.
// See eve-documentation/DECISIONS.md#decision-the-comparison-arms-score-per-turn-and-share-scaffolding.
public static class TranscriptContextBlock
{
    // The same budget the graph block uses. Two arms rationed differently would differ in how much
    // they had to work with, which is the comparison rather than an input to it.
    public const int DefaultCharacterBudget = 2000;

    public static string Render(IReadOnlyList<TranscriptSource> sources, int characterBudget = DefaultCharacterBudget)
    {
        if (sources.Count == 0)
            return string.Empty;

        var builder = new StringBuilder();
        builder.AppendLine("MaaS's memory of prior sessions. These are the highest-scoring matches for this prompt, not the complete history.");
        builder.AppendLine();

        int omitted = 0;

        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];

            // Whole turns are dropped rather than cut mid-sentence, since a truncated sentence can invert its meaning and a missing turn is merely missing.
            string entry = $"Memory {i + 1}: {source.Timestamp:u}" + Environment.NewLine +
                           $"{(source.Role == "Assistant" ? "Eve" : "User")}: " + Flatten(source.Text);

            if (builder.Length + entry.Length + 1 > characterBudget)
            {
                omitted++;
                continue;
            }

            builder.AppendLine(entry);
        }

        // Truncation is stated rather than hidden, so a thin answer can be traced to a budget rather
        // than mistaken for an empty history.
        if (omitted > 0)
            builder.AppendLine($"({omitted} turn(s) omitted for length.)");

        return builder.ToString().TrimEnd();
    }

    // Newlines are collapsed so one memory stays one entry. This is normalisation, not truncation:
    // no content is lost.
    private static string Flatten(string value)
        => string.IsNullOrEmpty(value) ? string.Empty : value.ReplaceLineEndings(" ").Trim();
}
