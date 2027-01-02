using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What pe, the Prompt Expert, said of a prompt's new words, sent with them by a chat: with her pass they are saved with no press, and with none they are refused.
// It is the chat's own telling, and nothing proves it: decision-a-prompts-words-are-saved-on-pes-review
public static class PromptReview
{
    public const string ReviewedByField = "reviewedBy";
    public const string VerdictField = "verdict";
    public const string TriedField = "tried";
    public const string TurnsField = "turns";
    public static IReadOnlyList<string> Fields { get; } = [ReviewedByField, VerdictField, TriedField, TurnsField];

    public const string Reviewer = "pe";
    public const string Passed = "Passed";
    public const int MostCharactersTried = 300;

    public const string WordsAlone = "Not saved: a chat sends a prompt's new words by themselves. Whatever else is to change goes in a call of its own, and waits for the person's press.";
    public const string NoReview = "Not saved: pe reads a prompt's new words before a chat may save them, and no review of hers came with these. Nothing waits for a press. Once she has passed them, send them again with reviewedBy, verdict, tried, turns and readVersion.";
    public const string NotPassed = "Not saved: pe did not pass these words. Mend them by what she said and have her read them again.";

    private const string Lead = $"{Reviewer} passed it, tried on ";

    // On whose word a version was saved from a chat with no press, or empty. Her pass is never shown as her own hand, since only the chat told it.
    public static string PassedBy(PromptTable.Version version)
        => version.SavedBy != PromptTable.Eve ? string.Empty
            : version.Why.StartsWith(Lead, StringComparison.Ordinal) ? $"{Reviewer} passed it, as eve told it"
            : version.Why.StartsWith(ApprovedWording.Lead, StringComparison.Ordinal) ? "eve, on your yes in a chat" : string.Empty;

    // What is kept with the version, where the review lets these words be saved; or why it doesn't.
    public static (string? Kept, string? Refusal) Read(JsonObject body)
    {
        if (!ApprovedWording.Covers(body))
            return (null, WordsAlone);
        if (Fields.All(field => body[field] is null))
            return (null, NoReview);
        if (!string.Equals(TextOf(body, ReviewedByField), Reviewer, StringComparison.OrdinalIgnoreCase))
            return (null, $"Not saved: {ReviewedByField} is {Reviewer}, who reads every prompt's new words.");
        if (!string.Equals(TextOf(body, VerdictField), Passed, StringComparison.OrdinalIgnoreCase))
            return (null, NotPassed);
        string tried = TextOf(body, TriedField);
        int turns = NumberOf(body, TurnsField) ?? 0;
        if (tried.Length is 0 or > MostCharactersTried || turns < 1)
            return (null, $"Not saved: {TriedField} says what these words were tried on and how it went, in at most {MostCharactersTried} characters, and {TurnsField} on how many turns, one at least.");
        // Her pass was of a change to one version, so it is held to that one.
        if (NumberOf(body, PromptTable.ReadVersionField) is null)
            return (null, $"Not saved: {PromptTable.ReadVersionField} is the version pe read these words against.");
        return ($"{Lead}{turns} {(turns == 1 ? "turn" : "turns")}: {tried}", null);
    }

    private static string TextOf(JsonObject body, string field) => body[field] is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty;

    private static int? NumberOf(JsonObject body, string field) => body[field] is JsonValue value && value.TryGetValue(out int number) ? number : null;
}
