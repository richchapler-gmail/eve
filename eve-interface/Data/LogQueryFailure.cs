using System;
using maas.Diagnostics;

namespace maas.Data;

// What a failed Logs read says, in a form the tab can show a reader: the banner takes the short form and the row keeps the long one.
// See eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
public sealed class LogQueryException : Exception
{
    public LogQueryException(string database, string table, int statusCode, string? reasonPhrase, string serviceBody, string query)
        : base($"Data Explorer log query failed: {statusCode} {reasonPhrase}. {serviceBody} "
               + $"Database '{database}', table '{table}'. Query: {query}")
    {
        Database = database;
        Table = table;
        StatusCode = statusCode;
        ReasonPhrase = reasonPhrase ?? string.Empty;
        ServiceBody = serviceBody ?? string.Empty;
        Query = query;
    }

    public string Database { get; }

    public string Table { get; }

    public int StatusCode { get; }

    public string ReasonPhrase { get; }

    // Kept as a property, because Kusto answers every bad request with one status and this body is the only place that says which kind.
    public string ServiceBody { get; }

    public string Query { get; }

    // Names the table, because Kusto answers an unknown table, an unknown column and a syntax error with the same body.
    public string ShortReason =>
        $"{StatusCode} {ReasonPhrase} reading table '{Table}' in database '{Database}'";
}

public static class LogQueryFailure
{
    // How much of an unrecognised failure fits in a banner before it stops being readable.
    public const int MaxReasonLength = 160;

    // An unexpected exception still says something specific, since a socket timeout and an expired credential are different problems.
    public static string Reason(Exception exception)
    {
        if (exception is LogQueryException typed)
            return typed.ShortReason;

        if (DataExplorerStoppedFailure.Matches(exception))
            return DataExplorerStoppedFailure.Sentence;

        string message = exception.Message ?? string.Empty;

        int newline = message.IndexOfAny(['\r', '\n']);
        if (newline >= 0)
            message = message[..newline];

        message = message.Trim();

        if (message.Length == 0)
            return exception.GetType().Name;

        return message.Length <= MaxReasonLength ? message : message[..MaxReasonLength].TrimEnd() + "...";
    }

    // The banner for a failed read. The word FAILED is in it, in a fixed position, so the tab cannot
    // degrade into showing less without saying why.
    public static string Banner(Exception exception, string sessionId)
        => Banner(Reason(exception), sessionId);

    public static string Banner(string reason, string sessionId)
        => $"Data Explorer logs FAILED: {reason}. Showing the local buffer for session {sessionId} instead.";

    // A table that does not exist yet is not a failure; the match is narrow, only the named table and only the phrases Kusto uses when it cannot resolve a name.
    public static bool ReadsAsMissingTable(Exception exception, string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName)) return false;
        if (exception is not LogQueryException typed) return false;

        // Names the table it was asked for. Anything else is a different problem wearing the same
        // status code.
        if (!typed.Table.Equals(tableName, StringComparison.OrdinalIgnoreCase)) return false;

        string body = typed.ServiceBody ?? string.Empty;

        // The service has to have said the name could not be resolved, AND have said it about this
        // table. A resolve failure on a COLUMN carries the same phrasing and is a real defect.
        bool saysUnresolved =
            body.Contains("Failed to resolve table or column expression", StringComparison.OrdinalIgnoreCase)
            || body.Contains("could not be resolved", StringComparison.OrdinalIgnoreCase)
            || body.Contains("EntityNotFound", StringComparison.OrdinalIgnoreCase)
            || body.Contains("Table not found", StringComparison.OrdinalIgnoreCase);

        if (!saysUnresolved) return false;

        return body.Contains(tableName, StringComparison.OrdinalIgnoreCase);
    }
}
