using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// One word the spelling pass changed, as typed and as the parse read it.
public sealed record PromptFix(string From, string To);

// What the Transcripts turn's Corrected row shows: its state in plain words or the corrected prompt, cut into parts with each changed word marked.
public sealed record PromptCorrectionShown(string State, IReadOnlyList<(string Text, bool Changed)> Parts, IReadOnlyList<PromptFix> Fixes);

// The parse's spelling pass as a turn keeps it, two bullets of the text enrich_prompt keeps, so the Transcripts page shows the prompt the parse read
// without a record of its own: the corrected prompt, or why there is none, then each word changed.
public static class PromptCorrection
{
    public const string CorrectedKey = "corrected";
    public const string CorrectedLabel = "corrected";
    public const string WordsKey = "correctedWords";
    public const string WordsLabel = "corrected words";

    public const string NoChanges = "no changes";
    public const string NotKept = "not kept";
    public const string NotChecked = "not checked: ";
    public const string Arrow = " → ";

    // enrich_prompt's bullet, as EnrichEntryPoints.Bullet writes every line of its kept text after the Packed Prompt.
    private const string Bullet = "• ";

    // The two bullets' values: the corrected prompt on one line and its changes, or "no changes", or why the pass could not run.
    public static (string Corrected, string Words) Lines(string corrected, IEnumerable<KeyValuePair<string, string>> fixes, string? error)
    {
        if (!string.IsNullOrWhiteSpace(error))
            return (NotChecked + OneLine(error), string.Empty);
        var changed = (fixes ?? []).Where(fix => fix.Key.Length > 0 && fix.Key != fix.Value).ToList();
        return changed.Count == 0
            ? (NoChanges, string.Empty)
            : (OneLine(corrected), string.Join(", ", changed.Select(fix => fix.Key + Arrow + fix.Value)));
    }

    // The row as a kept turn reads: not applicable with no Packed Prompt or nothing to correct, not kept for a turn packed before the pass was kept, else what the pass did.
    public static PromptCorrectionShown Read(string? kept, bool packed)
    {
        if (!packed)
            return Stated(TranscriptPlaceholders.NotApplicable);
        var lines = (kept ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).ToList();
        string? corrected = Value(lines, CorrectedLabel);
        if (corrected is null)
            return Stated(NotKept);
        if (corrected == NoChanges)
            return Stated(TranscriptPlaceholders.NotApplicable);
        if (corrected.StartsWith(NotChecked, StringComparison.Ordinal))
            return Stated(corrected);
        var fixes = (Value(lines, WordsLabel) ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split(Arrow, 2)).Where(pair => pair.Length == 2).Select(pair => new PromptFix(pair[0], pair[1])).ToList();
        return new PromptCorrectionShown(string.Empty, Marked(corrected, fixes.Select(fix => fix.To)), fixes);
    }

    // The corrected prompt cut where each changed word stands, so the page sets those words apart.
    public static IReadOnlyList<(string Text, bool Changed)> Marked(string corrected, IEnumerable<string> changedTo)
    {
        var words = changedTo.Where(word => word.Length > 0).Distinct(StringComparer.Ordinal).OrderByDescending(word => word.Length).ToList();
        if (words.Count == 0)
            return [(corrected, false)];
        var pattern = new Regex(@"(?<![\p{L}\p{N}])(" + string.Join("|", words.Select(Regex.Escape)) + @")(?![\p{L}\p{N}])", RegexOptions.CultureInvariant);
        var parts = new List<(string Text, bool Changed)>();
        int at = 0;
        foreach (Match match in pattern.Matches(corrected))
        {
            if (match.Index > at)
                parts.Add((corrected[at..match.Index], false));
            parts.Add((match.Value, true));
            at = match.Index + match.Length;
        }
        if (at < corrected.Length)
            parts.Add((corrected[at..], false));
        return parts;
    }

    private static PromptCorrectionShown Stated(string state) => new(state, [], []);

    private static string? Value(IReadOnlyList<string> lines, string label)
        => lines.FirstOrDefault(line => line.StartsWith(Bullet + label + ":", StringComparison.Ordinal)) is { } line ? line[(Bullet.Length + label.Length + 1)..].Trim() : null;

    private static string OneLine(string text) => Regex.Replace(text ?? string.Empty, @"\s*\n\s*", " ").Trim();
}
