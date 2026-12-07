using System;
using System.Collections.Generic;
using System.Linq;
using eve.Data;

namespace eve.Test;

// The Governance page's audits: the newest reading of each of the five audits every Run writes to Logs, so what the audits last found sits beside
// Purge and Backfill, where the page's name says governance lives. eve-documentation/DECISIONS.md#decision-every-run-audits-governance-beside-the-tests
public static class AuditReadings
{
    public const string Packages = "Packages";

    // In the order a Run writes them.
    public static IReadOnlyList<string> Names { get; } = [Packages, .. GovernanceAudit.Categories];

    // Each audit's newest Logs row: a Run writes each as "Name: what it found", type test.
    public static string LatestQuery
        => $"{EveTables.Logs} | where Type == '{LogTypes.Test}'"
            + " | extend Audit = extract(@'^([A-Za-z]+):', 1, Message)"
            + $" | where Audit in ({string.Join(", ", Names.Select(name => $"'{name}'"))})"
            + " | summarize arg_max(Timestamp, Level, Message) by Audit";

    // One reading per audit, in Names' order; an audit no Run has written yet reads as not run.
    public static IReadOnlyList<AuditReading> Read(IReadOnlyList<KustoRow> rows)
    {
        var newest = (rows ?? []).Where(row => row.Text("Audit") is { Length: > 0 })
            .GroupBy(row => row.Text("Audit")!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        return Names.Select(name => newest.TryGetValue(name, out var row)
                ? new AuditReading(name, row.Text("Level") ?? string.Empty, Detail(name, row.Text("Message")), row.Time("Timestamp"))
                : new AuditReading(name, string.Empty, "not run yet", null))
            .ToArray();
    }

    // The message without its own name, since the row already says which audit it is.
    private static string Detail(string name, string? message)
    {
        string text = message ?? string.Empty;
        return text.StartsWith(name + ":", StringComparison.Ordinal) ? text[(name.Length + 1)..].Trim() : text;
    }
}

// One audit's newest reading: its name, INFO when clean or ERROR when it found something, what it found, and when the Run wrote it.
public sealed record AuditReading(string Name, string Level, string Detail, DateTimeOffset? When)
{
    public bool IsClean => string.Equals(Level, "INFO", StringComparison.OrdinalIgnoreCase);
}
