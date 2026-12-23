using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using maas.Diagnostics;

namespace maas.Data;

// Narration, onto the records Event Hub, so the call handler reaches Logs with the credential it already holds.
// One event per line, batched into one send; a failed write throws so AppLog leaves the batch pending and retries.
public sealed class EventHubAppLogSink : IAppLogSink
{
    private readonly SendEvent _writer;
    private readonly Func<string> _conversationId;

    public EventHubAppLogSink(SendEvent writer, Func<string>? conversationId = null)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _conversationId = conversationId ?? (() => string.Empty);
    }

    public string Destination => "the Event Hub";

    public async Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
            return;

        string conversation = _conversationId();

        var rows = new LogCapture[entries.Count];
        for (int index = 0; index < entries.Count; index++)
            rows[index] = ToCapture(entries[index], conversation);

        await _writer.SendAsync(SendEvent.LogKind, rows, cancellationToken).ConfigureAwait(false);
    }

    // Empty rather than null for what narration never carries: empty means this kind of row never had it, null means unknown.
    internal static LogCapture ToCapture(LogEntry entry, string conversationId)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new LogCapture(
            LogId: entry.LogId,
            Timestamp: entry.Timestamp,
            Type: string.IsNullOrWhiteSpace(entry.Type) ? LogTypes.Windows : entry.Type,
            Activity: entry.Activity ?? string.Empty,
            Outcome: entry.Outcome ?? string.Empty,
            Level: entry.Level,
            ConversationId: conversationId ?? string.Empty,
            ExchangeId: string.Empty,
            Message: entry.Message ?? string.Empty,
            Reason: string.Empty,
            DurationMs: 0,
            Channel: entry.Channel ?? string.Empty,
            TranscriptId: entry.TurnId ?? string.Empty,
            Source: entry.Source ?? string.Empty);
    }
}
