using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;


namespace maas.Import;

// A set that is not LongMemEval's own is rewritten as LongMemEval instances before it is uploaded, each benchmark by its own converter.
// MemoryAgentBench's parquet file is read through Data Explorer (ImportLongMemEval), so it is counted on import rather than on download.
public static class BenchmarkConversion
{
    // Null when the set can only be counted once Data Explorer has read it.
    public static async Task<int?> CountAsync(LongMemEvalFlavor flavor, string path, CancellationToken cancellationToken)
        => flavor.Benchmark switch
        {
            LoCoMoConversion.Benchmark => LoCoMoConversion.Convert(await File.ReadAllTextAsync(path, cancellationToken)).Count,
            MemoryAgentBenchConversion.Benchmark => null,
            BEAMConversion.Benchmark => BEAMConversion.QuestionCount(await File.ReadAllTextAsync(path, cancellationToken)),
            PerLTQAConversion.Benchmark => PerLTQAConversion.QuestionCount(await File.ReadAllTextAsync(CompanionPath(flavor, path), cancellationToken),
                await File.ReadAllTextAsync(path, cancellationToken)),
            _ => throw new InvalidOperationException($"{flavor.Benchmark} has no converter.")
        };

    // A set's second file sits beside its first, under its own name.
    public static string CompanionPath(LongMemEvalFlavor flavor, string path)
        => Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, flavor.CompanionFileName ?? throw new InvalidOperationException($"{flavor.Name} has no second file."));

    // Written one instance at a time, since a part's rewrite can run past the size one string can hold.
    public static async Task<int> WriteAsync(IEnumerable<JsonObject> instances, string upload, CancellationToken cancellationToken)
    {
        int written = 0;
        await using var file = File.Create(upload);
        await using var writer = new Utf8JsonWriter(file);
        writer.WriteStartArray();
        foreach (var instance in instances)
        {
            cancellationToken.ThrowIfCancellationRequested();
            instance.WriteTo(writer);
            written++;
            if (written % 100 == 0)
                await writer.FlushAsync(cancellationToken);
        }
        writer.WriteEndArray();
        await writer.FlushAsync(cancellationToken);
        return written;
    }
}
