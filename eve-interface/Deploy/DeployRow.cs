using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;


namespace maas.Deploy;

public enum DeployRowState
{
    Value,
    Null,
    New
}

// One setting on the Deploy page: what it is, what it resolved to, where that
// value came from, and whether the most recent deploy produced it.
public sealed class DeployRow
{
    private DeployRow(string label, string? value, string source, DeployRowState state)
    {
        Label = label;
        RawValue = value;
        Source = source;
        State = state;
    }

    public string Label { get; }

    public string? RawValue { get; }

    public string Source { get; }

    public DeployRowState State { get; }

    // NULL is rendered explicitly: a missing value is information, not an empty cell.
    public string DisplayValue => State == DeployRowState.Null ? "NULL" : RawValue ?? "NULL";

    // Read-only detail is diagnostics rather than settings, so it collapses to one concatenated
    // line instead of costing a row each.
    public string ToSummary() => $"{Label}: {DisplayValue}";

    public static string Summarize(IEnumerable<DeployRow> rows)
    {
        string joined = string.Join("  |  ", rows.Select(row => row.ToSummary()));
        return string.IsNullOrWhiteSpace(joined) ? string.Empty : $"Additional Properties: {joined}";
    }

    public static DeployRow Create(string label, string? value, string source, bool isNew = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new DeployRow(label, null, source, DeployRowState.Null);

        return new DeployRow(label, value, source, isNew ? DeployRowState.New : DeployRowState.Value);
    }
}
