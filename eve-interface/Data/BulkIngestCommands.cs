using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace maas.Data;

// The text of a bulk load into Data Explorer: the cluster reads a file itself, asynchronously, and the load is followed by its operation id.
// The one path for loading a file, beside streaming through the Event Hub and a single-row insert for a save.
public static class BulkIngestCommands
{
    // One column filled from the record (a JSON path) or from a value the load supplies for every row.
    public sealed record ColumnMapping(string Column, string? Path = null, string? ConstantValue = null);

    // The cluster pulls the file from its web address; nothing passes through the machine that sends the command.
    public static string IngestFromUrl(string table, string url, string format, IReadOnlyList<ColumnMapping> mapping)
    {
        var columns = new List<object>(mapping.Count);
        foreach (var column in mapping)
        {
            columns.Add(column.ConstantValue is { } constant
                ? new { column = column.Column, Properties = (object)new { ConstValue = constant } }
                : new { column = column.Column, Properties = (object)new { Path = column.Path ?? "$" } });
        }

        return $".ingest async into table {table} (h'{url}') with (format='{format}', ingestionMapping='{JsonSerializer.Serialize(columns)}')";
    }

    public static string OperationQuery(string operationId) => $".show operations {operationId}";

    // ---- a file on this machine, uploaded to the cluster's own temporary storage first -------------------

    // The cluster's data management endpoint, which hands out its temporary storage: the query host with "ingest-" before it.
    public static string IngestionEndpoint(string queryUri)
    {
        var uri = new Uri(queryUri);
        return $"{uri.Scheme}://ingest-{uri.Host}";
    }

    public const string IngestionResourcesCommand = ".get ingestion resources";

    // The containers, each with its signed address, that the cluster lends for files on their way in; it empties them itself.
    public static IReadOnlyList<string> TempStorageRoots(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Text("ResourceTypeName") == "TempStorage")
               .Select(row => row.Text("StorageRoot") ?? string.Empty)
               .Where(root => root.Length > 0)
               .ToArray();

    // One file in a lent container, signed by the container's own signature.
    public static string BlobAddress(string containerRoot, string blobName)
    {
        int query = containerRoot.IndexOf('?');
        return query < 0
            ? $"{containerRoot.TrimEnd('/')}/{blobName}"
            : $"{containerRoot[..query].TrimEnd('/')}/{blobName}{containerRoot[query..]}";
    }

    // Block ids must all be the same length before encoding, so the index is padded.
    public static string BlockId(int index) => Convert.ToBase64String(Encoding.UTF8.GetBytes(index.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)));

    public static string BlockListBody(IEnumerable<string> blockIds)
        => "<?xml version=\"1.0\" encoding=\"utf-8\"?><BlockList>" + string.Concat(blockIds.Select(id => $"<Latest>{id}</Latest>")) + "</BlockList>";

    // A signed address is a credential for as long as it lasts, so it never reaches a log or the screen.
    public static string RemoveSignatures(string text)
        => Regex.Replace(text ?? string.Empty, @"(https://[^\s'""?]+)\?[^\s'""]+", "$1?<signature removed>");

    // "reading X into Y: Running, Ingesting 3 of 5 blobs, elapsed 1:05s": the operation's state said in words, its own status after it where
    // Data Explorer gives one, and the time waited, by the status rules.
    public static string WaitLine(string description, string state, string? status, TimeSpan elapsed)
    {
        string meaning = state switch
        {
            "Scheduled" => "Scheduled, waiting for Data Explorer to start it",
            "InProgress" => "Running",
            _ => state
        };
        string said = string.IsNullOrWhiteSpace(status) ? string.Empty : ", " + status.Trim().TrimEnd('.');
        return $"{description}: {meaning}{said}, elapsed {Clock(elapsed)}";
    }

    // "reading X into Y: Throttled at Data Explorer's ingestion limit, sending again in 30s, attempt 2 of 10, elapsed 1:05s".
    public static string ThrottledLine(string description, int throttled, TimeSpan wait, TimeSpan elapsed)
        => $"{description}: Throttled at Data Explorer's ingestion limit, sending again in {(int)wait.TotalSeconds}s, attempt {throttled + 1} of {ThrottleAttempts + 1}, elapsed {Clock(elapsed)}";

    // Data Explorer stops a command it throttles rather than holding it, so it is sent again after a wait that doubles to five minutes;
    // the waits add to about half an hour, and past them the load fails with what it met. eve-documentation/DECISIONS.md#platform-a-throttled-data-explorer-command-is-stopped-not-queued
    public const int ThrottleAttempts = 10;

    public static TimeSpan? ThrottleWait(int throttled)
        => throttled < 1 || throttled > ThrottleAttempts ? null : TimeSpan.FromSeconds(Math.Min(300, 15 << Math.Min(throttled - 1, 5)));

    // An asynchronous command is done when its operation leaves InProgress; Throttled means Data Explorer stopped it unrun, so it is sent again.
    public static OperationOutcome Outcome(string state) => state switch
    {
        "Completed" => OperationOutcome.Completed,
        "InProgress" or "Scheduled" or "" => OperationOutcome.Running,
        "Throttled" => OperationOutcome.Throttled,
        _ => OperationOutcome.Failed
    };

    private static string Clock(TimeSpan elapsed) => $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}s";
}

public enum OperationOutcome
{
    Running,
    Completed,
    Throttled,
    Failed
}
