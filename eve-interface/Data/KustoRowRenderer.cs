using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace maas.Data;

// Renders rows as Kusto ingest commands, where a quoting bug silently corrupts memory: eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.
// Dynamic columns travel as JSON strings and a trailing project converts them and fixes the column order.
public static class KustoRowRenderer
{

    // One renderer for every log row so the escaping exists once; SourceTranscriptIds and Detail travel as strings and parse_json restores them.
    // Every row handed in is rendered, with no skip-the-empty-ones branch.
    public static string RenderLogs(IReadOnlyList<LogRecord> rows, string tableName)
    {
        if (rows.Count == 0)
            throw new ArgumentException("Nothing to write.", nameof(rows));

        var literals = rows.Select(row => string.Join(", ",
            KustoText.Quote(row.LogId),
            Timestamp(row.Timestamp),
            KustoText.Quote(row.Type),
            KustoText.Quote(row.Activity),
            KustoText.Quote(row.Outcome),
            KustoText.Quote(row.Level),
            KustoText.Quote(row.ConversationId),
            KustoText.Quote(row.ExchangeId),
            KustoText.Quote(Json(row.SourceTranscriptIds)),
            KustoText.Quote(row.Message),
            KustoText.Quote(row.Reason),
            Long(row.DurationMs),
            KustoText.Quote(JsonDetail(row.Detail)),
            KustoText.Quote(row.Channel),
            KustoText.Quote(row.TurnId),
            KustoText.Quote(row.Source)));

        return Compose(
            tableName,
            "LogId: string, Timestamp: datetime, Type: string, Activity: string, Outcome: string, Level: string, ConversationId: string, ExchangeId: string, SourceTranscriptIdsJson: string, Message: string, Reason: string, DurationMs: long, DetailJson: string, Channel: string, TurnId: string, Source: string",
            literals,
            "LogId, Timestamp, Type, Activity, Outcome, Level, ConversationId, ExchangeId, SourceTranscriptIds = parse_json(SourceTranscriptIdsJson), Message, Reason, DurationMs, Detail = parse_json(DetailJson), Channel, TurnId, Source");
    }

    // One row per model API call, in the same command shape as RenderLogs, with no dynamic columns and nothing priced on the way in.
    // See eve-documentation/DECISIONS.md#decision-costs-store-tokens-and-money-is-derived-on-read.
    public static string RenderCosts(IReadOnlyList<CostEntry> rows, string tableName)
    {
        if (rows.Count == 0)
            throw new ArgumentException("Nothing to write.", nameof(rows));

        var literals = rows.Select(row => string.Join(", ",
            Timestamp(row.Timestamp),
            KustoText.Quote(row.CallId),
            KustoText.Quote(row.Caller),
            KustoText.Quote(row.Channel),
            KustoText.Quote(row.Model),
            Int(row.InputTokens),
            Int(row.CacheWriteTokens),
            Int(row.CacheReadTokens),
            Int(row.OutputTokens),
            Bool(row.Measured),
            KustoText.Quote(row.TurnId)));

        return Compose(
            tableName,
            "Timestamp: datetime, CallId: string, Caller: string, Channel: string, Model: string, InputTokens: int, CacheWriteTokens: int, CacheReadTokens: int, OutputTokens: int, Measured: bool, TurnId: string",
            literals,
            "Timestamp, CallId, Caller, Channel, Model, InputTokens, CacheWriteTokens, CacheReadTokens, OutputTokens, Measured, TurnId");
    }

    // Serialized with object values so a count stays a JSON number and a summarize over Detail is arithmetic rather than a text parse.
    private static string JsonDetail(IReadOnlyDictionary<string, object?> value)
        => value.Count == 0 ? "{}" : JsonSerializer.Serialize(value);

    private static string Compose(string tableName, string columns, IEnumerable<string> rowLiterals, string projection)
    {
        var builder = new StringBuilder();
        builder.Append(".set-or-append ").Append(tableName).AppendLine(" <|");
        builder.Append("datatable(").Append(columns).AppendLine(")");
        builder.AppendLine("[");
        builder.AppendLine(string.Join("," + Environment.NewLine, rowLiterals.Select(row => "    " + row)));
        builder.AppendLine("]");
        builder.Append("| project ").Append(projection);
        return builder.ToString();
    }

    private static string Real(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return "0.0";

        return Math.Clamp(value, 0, 1).ToString("0.0####", CultureInfo.InvariantCulture);
    }

    private static string Long(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Kusto's bool literal is lower case. `True` parses as an identifier, not a value.
    private static string Bool(bool value) => value ? "true" : "false";

    private static string Timestamp(DateTimeOffset value)
        => "datetime(" + value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture) + ")";

    private static string Json(IReadOnlyDictionary<string, string> value)
        => value.Count == 0 ? "{}" : JsonSerializer.Serialize(value);

    private static string Json(IReadOnlyList<string> value)
        => value.Count == 0 ? "[]" : JsonSerializer.Serialize(value);
}
