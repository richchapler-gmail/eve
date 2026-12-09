using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// MemoryAgentBench's parquet file is read by Data Explorer, not the desktop: it is ingested as parquet into a staging table of its own, read
// back a row at a time, and rewritten on the desktop as LongMemEval instances. No package can be added on the owner's machine to read
// parquet. eve-documentation/DECISIONS.md#platform-no-nuget-package-can-be-added-on-richs-machine
public static class MemoryAgentBenchStaging
{
    public const string RawSchema = "Context:string, Questions:dynamic, Answers:dynamic, Source:string";

    public static string RawTable(LongMemEvalFlavor flavor) => "MemoryAgentBenchRaw_" + flavor.Id.Replace('-', '_');

    // A document can run past the 1 MB a cell holds by default.
    public static string ContextEncodingCommand(LongMemEvalFlavor flavor)
        => $".alter column {RawTable(flavor)}.Context policy encoding type='{LongMemEvalPublication.InstanceEncoding}'";

    public static string IngestCommand(LongMemEvalFlavor flavor, string fileAddress)
        => BulkIngestCommands.IngestFromUrl(RawTable(flavor), fileAddress, "parquet",
        [
            new("Context", Path: "$.context"),
            new("Questions", Path: "$.questions"),
            new("Answers", Path: "$.answers"),
            new("Source", Path: "$.metadata.source")
        ]);

    // A row's key is the hash of its source and document, so the rows come back in the same order on every import, whatever order they landed in.
    private static string KeyExpression => "hash_sha256(strcat(Source, '|', Context))";

    public static string KeysQuery(LongMemEvalFlavor flavor)
        => $"{RawTable(flavor)} | project Key = {KeyExpression}, Source | order by Source asc, Key asc | project Key";

    // One row at a time, so a part whose documents run to many megabytes never meets the cap on one query's result.
    public static string RowQuery(LongMemEvalFlavor flavor, string key)
        => $"{RawTable(flavor)} | where {KeyExpression} == {KustoText.Quote(key)} | take 1 | project Context, Questions, Answers, Source";

    public static MemoryAgentBenchRow ReadRow(KustoRow row)
        => new(row.Text("Context") ?? string.Empty, Strings(row.Raw("Questions")), Lists(row.Raw("Answers")), row.Text("Source") ?? string.Empty);

    private static IReadOnlyList<string> Strings(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().Select(Text).ToArray()
            : [];
    }

    private static IReadOnlyList<IReadOnlyList<string>> Lists(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        return document.RootElement.EnumerateArray()
            .Select(item => (IReadOnlyList<string>)(item.ValueKind == JsonValueKind.Array ? item.EnumerateArray().Select(Text).ToArray() : [Text(item)]))
            .ToArray();
    }

    private static string Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : element.ToString();
}
