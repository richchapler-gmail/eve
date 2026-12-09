using System.Collections.Generic;
using maas.Diagnostics;

namespace maas;

// The state of a failed read is carried as a field, not as text in the label: eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
// FromDataExplorer says whether the rows can be paged; the local buffer is handed over whole each time, so appending it would show lines twice.
public sealed record LogDisplayResult(
    string SourceLabel,
    IReadOnlyList<LogEntry> Entries,
    string? FailureReason = null,
    bool FromDataExplorer = false)
{
    public bool Failed => !string.IsNullOrEmpty(FailureReason);
}
