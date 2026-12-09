using System;
using System.Text.RegularExpressions;
using maas.Controls;


namespace maas.Deploy;

public static class DeployRowDisplay
{
    private static readonly Regex LeadingVerdict = new(@"^\s*(?:found|confirmed)\b[\s:,-]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FoundWord = new(@"\bfound\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Name(string stepId, bool hasHeldValue, string? value, string? resourceName)
        => !string.IsNullOrWhiteSpace(resourceName)
            ? resourceName
            : (stepId is "azure-application-registration" || !hasHeldValue
            ? string.Empty
            : value ?? string.Empty);

    // A confirmed row's comment keeps only what adds to the badge, which already says Confirmed, and the Name column, which already says the name.
    public static string Comments(DeployStepState state, string status, string? name = null)
    {
        if (state != DeployStepState.Confirmed)
            return status;

        string comment = ConfirmedComment(LeadingVerdict.Replace(status, string.Empty));

        // A name after "on", "to" and the like is what the sentence is about, as in a role row's "Data Factory on Event Hub", so it stays;
        // so does a name inside an address, "https://eveapimanagement.azure-api.net", which without it reads "https://.azure-api.net".
        if (!string.IsNullOrWhiteSpace(name))
            comment = Regex.Replace(comment, @"(?<!\b(?i:on|in|of|to|for|from|at|by|with)\s+)(?<![\w\-./])" + Regex.Escape(name) + @"(?![\w\-]|\.\w)", string.Empty, RegexOptions.CultureInvariant);

        comment = Regex.Replace(comment, @"\s{2,}", " ").Trim().Trim(':', ',', '|', '-').Trim();
        return comment.StartsWith('(') && comment.EndsWith(')') && comment.IndexOf(')') == comment.Length - 1
            ? comment[1..^1]
            : comment;
    }

    // The check's lines on one wrapping line, so the evidence uses the detail's full width rather than one short line each.
    public static string JoinEvidence(System.Collections.Generic.IEnumerable<string> lines)
        => string.Join(" | ", lines);

    // About one line of the opened row at the Deploy page's usual width; longer evidence goes behind its chevron.
    public const int InlineEvidenceCharacters = 180;

    public static bool EvidenceFitsOnOneLine(string evidence)
        => (evidence ?? string.Empty).Length <= InlineEvidenceCharacters;

    // The detail's first line: the result, then each label and value, pipe-joined so it reads across the full width.
    public static string Headline(string? result, System.Collections.Generic.IEnumerable<(string Label, string Value)> details)
    {
        var parts = new System.Collections.Generic.List<string>();

        if (!string.IsNullOrWhiteSpace(result))
            parts.Add(result);

        foreach (var (label, value) in details)
            parts.Add($"{label} {value}");

        return JoinEvidence(parts);
    }

    // The type without its qualifier, because the name beside it says which one; a row with no name keeps the qualifier, or rows of one type would read alike.
    public static string ResourceTypeLabel(string resourceType, string? name)
    {
        int open = resourceType.LastIndexOf(" (", StringComparison.Ordinal);

        return string.IsNullOrWhiteSpace(name) || open <= 0 || !resourceType.EndsWith(')')
            ? resourceType
            : resourceType[..open];
    }

    // Null for a blank cell, because WinUI draws an empty string tooltip as an empty white box under the pointer.
    public static string? Tooltip(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    // The row's own badge. Confirming is layered over the state rather than replacing it, so the row resolves back when the probe returns or is cancelled.
    public static BadgeState Badge(DeployStepState state, bool checking) => checking
        ? BadgeState.Confirming
        : state switch
        {
            DeployStepState.Running => BadgeState.Running,
            DeployStepState.Pending => BadgeState.Pending,
            DeployStepState.ConfigurationPending => BadgeState.ConfigurationPending,
            DeployStepState.Confirmed => BadgeState.Confirmed,
            DeployStepState.FailedToConfirm => BadgeState.FailedToConfirm,
            DeployStepState.NotProven => BadgeState.NotProven,
            DeployStepState.Divergent => BadgeState.Divergent,
            DeployStepState.Error => BadgeState.Error,
            _ => BadgeState.Unconfirmed
        };

    public static string ConfirmedComment(string detail)
        => FoundWord.Replace(detail, match => char.IsUpper(match.Value[0]) ? "Confirmed" : "confirmed");
}
