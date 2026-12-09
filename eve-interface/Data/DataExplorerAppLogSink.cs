using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Diagnostics;

namespace maas.Data;

// Ships narration to the Logs table over the Kusto connection.
// It uses KustoStore purely as the connection, as CostStore does, for the shared auth, retry and 403 hint.
public sealed class DataExplorerAppLogSink : IAppLogSink
{
    private readonly KustoStore _transport;
    private readonly string _table;
    private readonly Func<string> _conversationId;

    public DataExplorerAppLogSink(KustoStore transport, string table, Func<string>? conversationId = null)
    {
        _transport = transport;
        _table = table;
        _conversationId = conversationId ?? (() => string.Empty);
    }

    public string Destination => "Azure Data Explorer";

    public async Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
            return;

        string conversation = _conversationId();

        var rows = entries
            .Select(entry => LogRecord.ForNarration(
                entry.LogId,
                entry.Timestamp,
                entry.Level,
                entry.Message,
                conversation,
                entry.Type,
                entry.Channel,
                entry.TurnId,
                entry.Source))
            .ToArray();

        // One multi-row command rather than one command per line.
        string command = KustoRowRenderer.RenderLogs(rows, _table);
        await _transport.ExecuteCommandAsync(command, cancellationToken).ConfigureAwait(false);
    }
}
