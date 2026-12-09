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

    // "reading X into Y: Throttled, Data Explorer is at its ingestion limit, elapsed 8:12s": the operation's state said in words, its own status
    // after it where Data Explorer gives one, and the time waited, by the status rules.
    public static string WaitLine(string description, string state, string? status, TimeSpan elapsed)
    {
        string meaning = state switch
        {
            "Throttled" => "Throttled, Data Explorer is at its ingestion limit and holds it in line",
            "Scheduled" => "Scheduled, waiting for Data Explorer to start it",
            "InProgress" => "Running",
            _ => state
        };
        string said = string.IsNullOrWhiteSpace(status) ? string.Empty : ", " + status.Trim().TrimEnd('.');
        string clock = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}s";
        return $"{description}: {meaning}{said}, elapsed {clock}";
    }

    // An asynchronous command is done when its operation leaves InProgress; anything but Completed is a failure.
    public static bool? OperationSucceeded(string state) => state switch
    {
        "Completed" => true,
        "InProgress" or "Scheduled" or "Throttled" or "" => null,
        _ => false
    };
}
