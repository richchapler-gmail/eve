using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One file of a benchmark set as its source serves it, and where the function app keeps it.
public sealed record BenchmarkFile(string Url, string Path);

// A benchmark set as download_benchmark, import_benchmark and stage_benchmark name it and keep it: found by id or title, its files kept in the
// benchmarks container under the set's id. eve-documentation/DECISIONS.md#decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes
public static class BenchmarkFiles
{
    // The MCP tools and the functions behind them, one name each.
    public const string DownloadFunctionName = "download_benchmark";
    public const string ImportFunctionName = "import_benchmark";
    public const string StageFunctionName = "stage_benchmark";

    public const string ContainerName = "benchmarks";

    // Every set's id, as the tools' schema lists them.
    public static IReadOnlyList<string> Ids => LongMemEvalPublication.Flavors.Select(flavor => flavor.Id).ToArray();

    // A set by its id or its title, in any case and spacing; anything else, an address among them, finds nothing.
    public static LongMemEvalFlavor? Find(string? named)
    {
        string wanted = (named ?? string.Empty).Trim();
        if (wanted.Length == 0)
            return null;
        return LongMemEvalPublication.Flavors.FirstOrDefault(flavor => string.Equals(flavor.Id, wanted, StringComparison.OrdinalIgnoreCase))
            ?? LongMemEvalPublication.Flavors.FirstOrDefault(flavor => string.Equals(flavor.Title, wanted, StringComparison.OrdinalIgnoreCase));
    }

    // The set's own file, its second file where it has one, and BEAM's chat and questions for each conversation at its fixed commit.
    public static IReadOnlyList<BenchmarkFile> Files(LongMemEvalFlavor flavor)
    {
        ArgumentNullException.ThrowIfNull(flavor);
        if (flavor.Benchmark == BEAMConversion.Benchmark)
        {
            string scale = BEAMConversion.Scales[flavor.Id];
            return Enumerable.Range(1, BEAMConversion.Conversations[scale])
                .SelectMany(conversation => new[] { BEAMConversion.ChatFile, BEAMConversion.QuestionsFile }
                    .Select(file => new BenchmarkFile(BEAMConversion.FileUrl(scale, conversation, file), $"{flavor.Id}/{conversation}/{file}")))
                .ToArray();
        }

        var files = new List<BenchmarkFile> { new(LongMemEvalPublication.FileUrl(flavor), MainPath(flavor)) };
        if (flavor.CompanionUrl is { } companion)
            files.Add(new(companion, CompanionPath(flavor)));
        return files;
    }

    public static string MainPath(LongMemEvalFlavor flavor) => $"{flavor.Id}/{flavor.FileName}";

    public static string CompanionPath(LongMemEvalFlavor flavor)
        => $"{flavor.Id}/{flavor.CompanionFileName ?? throw new InvalidOperationException($"{flavor.Name} has no second file.")}";

    // The set rewritten as LongMemEval instances, beside the files as served, which the import splits into chunks.
    public static string LoadedPath(LongMemEvalFlavor flavor) => $"{flavor.Id}/{flavor.LoadedFileName}";
}
