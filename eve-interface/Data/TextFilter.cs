using System;
using System.Collections.Generic;
using System.Linq;

namespace maas;

// How a heading's text filter compares, chosen from the heading's panel; the labels are what the panel's list shows.
public enum TextOperator
{
    Contains,
    DoesNotContain,
    IsEqualTo,
    StartsWith,
}

// A heading's text filter: an operator and a value, matched without regard to case; no value matches every row, whatever the operator.
public sealed record TextFilter(TextOperator Operator, string Value)
{
    public static readonly TextFilter None = new(TextOperator.Contains, string.Empty);

    public static IReadOnlyList<string> Labels { get; } = Enum.GetValues<TextOperator>().Select(Label).ToArray();

    public bool IsEmpty => Value.Length == 0;

    public static string Label(TextOperator op) => op switch
    {
        TextOperator.DoesNotContain => "does not contain",
        TextOperator.IsEqualTo => "is equal to",
        TextOperator.StartsWith => "starts with",
        _ => "contains",
    };

    public static TextOperator FromIndex(int index)
        => index >= 0 && index < Labels.Count ? Enum.GetValues<TextOperator>()[index] : TextOperator.Contains;

    public bool Matches(string? text)
    {
        if (IsEmpty)
            return true;
        string held = text ?? string.Empty;
        return Operator switch
        {
            TextOperator.DoesNotContain => !held.Contains(Value, StringComparison.OrdinalIgnoreCase),
            TextOperator.IsEqualTo => string.Equals(held.Trim(), Value, StringComparison.OrdinalIgnoreCase),
            TextOperator.StartsWith => held.TrimStart().StartsWith(Value, StringComparison.OrdinalIgnoreCase),
            _ => held.Contains(Value, StringComparison.OrdinalIgnoreCase),
        };
    }

    // A row of several texts passes when one of them matches; "does not contain" passes only when none holds the value, so it hides every row that does.
    public bool MatchesAny(IEnumerable<string?> texts)
    {
        if (IsEmpty)
            return true;
        return Operator == TextOperator.DoesNotContain
            ? texts.All(Matches)
            : texts.Any(Matches);
    }
}
