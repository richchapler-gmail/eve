using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// One LongMemEval set's downloaded file, loaded into Questions and Conversations beside every other benchmark's a chunk at a time: each chunk uploaded
// to the cluster's own temporary storage, ingested into the set's staging table, checked, and split in KQL straight into the live tables, so its
// questions can be played as soon as it lands and an import that stops resumes from the questions already loaded.
// eve-documentation/DECISIONS.md#decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions
public static class ImportLongMemEval
{
    // What the import did, for the card: whether it loaded or found the set already current, and what Data Explorer now holds.
    public sealed record Outcome(bool Loaded, string Summary);

    public static async Task<Outcome> RunAsync(
        DataExplorerClient kusto,
        DataExplorerClient ingestion,
        LongMemEvalFlavor flavor,
        string folder,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string path = LongMemEvalLocalFiles.FilePath(folder, flavor);
        var file = LongMemEvalLocalFiles.ReadRecordFrom(path);
        if (file is null || !File.Exists(path))
            throw new InvalidOperationException($"There is no downloaded {flavor.FileName} in {folder}; download it first.");

        await kusto.EnsureTableAsync(EveTables.Questions, Spaced(LongMemEvalPublication.ExpectedQuestionsSchema), cancellationToken);
        await kusto.EnsureTableAsync(EveTables.Conversations, Spaced(LongMemEvalPublication.ExpectedTurnsSchema), cancellationToken);

        var stored = KustoTable.Read(await kusto.QueryAsync(LongMemEvalPublication.LoadedQuery, cancellationToken))
            .Select(row => (row.Text("Flavor") ?? string.Empty, row.Text("Revision") ?? string.Empty, row.Int("Questions")))
            .ToArray();
        long turns = Count(await kusto.QueryAsync(LongMemEvalPublication.TurnCountQuery, cancellationToken));
        string? reason = LongMemEvalPublication.LoadNeeded(file, stored, flavor, turns);
        if (reason is null)
        {
            string current = $"{flavor.Name} is already loaded from revision {Short(file.Revision)}, {file.Questions} questions; nothing to do.";
            log.Success(current);
            return new Outcome(false, current);
        }

        log.Step($"Loading {flavor.Name} because {reason}");
        string instances = LongMemEvalPublication.InstancesTable(flavor);

        try
        {
            // Another revision's questions go first, so the set never holds two at once; this revision's stay, and the chunks skip them.
            if (stored.Any(row => row.Item1 == flavor.Id && row.Item2 != file.Revision))
                await IngestInBulk.RunAsync(kusto, $"removing {flavor.Name}'s questions from an earlier revision", LongMemEvalPublication.RemoveQuestionsCommand(flavor), log, cancellationToken);

            // A converted set uploads its rewrite, written beside the file as served so the download itself stays byte for byte.
            string upload = path;
            if (flavor.IsConverted)
            {
                upload = Path.Combine(folder, flavor.LoadedFileName);
                log.Step($"Rewriting {flavor.FileName} as LongMemEval instances");
                var instancesToWrite = flavor.Benchmark switch
                {
                    MemoryAgentBenchConversion.Benchmark => MemoryAgentBenchConversion.Instances(await ReadMemoryAgentBenchAsync(kusto, ingestion, flavor, path, log, cancellationToken),
                        MemoryAgentBenchConversion.Parts[flavor.Id].QuestionType),
                    PerLTQAConversion.Benchmark => PerLTQAConversion.Instances(await File.ReadAllTextAsync(BenchmarkConversion.CompanionPath(flavor, path), cancellationToken),
                        await File.ReadAllTextAsync(path, cancellationToken)),
                    BEAMConversion.Benchmark => BEAMConversion.Instances(await File.ReadAllTextAsync(path, cancellationToken), BEAMConversion.Scales[flavor.Id]),
                    _ => LoCoMoConversion.Convert(await File.ReadAllTextAsync(path, cancellationToken)).OfType<System.Text.Json.Nodes.JsonObject>()
                };
                int converted = await BenchmarkConversion.WriteAsync(instancesToWrite, upload, cancellationToken);
                log.Detail($"{flavor.Name}: {converted} questions in {flavor.LoadedFileName}");
                // A set counted only now has its record say so, so the next import finds it current.
                if (file.Questions != converted)
                {
                    file = file with { Questions = converted };
                    await File.WriteAllTextAsync(LongMemEvalLocalFiles.RecordPath(path), LongMemEvalLocalFiles.WriteRecord(file), cancellationToken);
                }
            }

            var loaded = KustoTable.Read(await kusto.QueryAsync(LongMemEvalPublication.LoadedQuestionIdsQuery(flavor, file.Revision), cancellationToken))
                .Select(row => row.Text("QuestionId") ?? string.Empty).ToHashSet(StringComparer.Ordinal);
            if (loaded.Count > 0)
                log.Detail($"{flavor.Name}: {loaded.Count} of {file.Questions} questions already loaded; carrying on from there");

            await using var stream = File.OpenRead(upload);
            await foreach (var chunk in BenchmarkChunks.SplitAsync(stream, loaded, ChunkQuestions, ChunkChars, cancellationToken))
            {
                await LoadChunkAsync(kusto, ingestion, flavor, file.Revision, chunk, folder, log, cancellationToken);
                loaded.UnionWith(chunk.QuestionIds);
                log.Step($"Chunk {chunk.Number}: {loaded.Count} of {file.Questions} questions loaded");
            }

            long inQuestions = Count(await kusto.QueryAsync(
                $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor.Id)} and Revision == {KustoText.Quote(file.Revision)} | summarize Count = count_distinct(QuestionId)", cancellationToken));
            if (inQuestions != file.Questions)
                throw new InvalidDataException($"{EveTables.Questions} holds {inQuestions} of {flavor.Name}'s {file.Questions} questions; import again to load the rest.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(BulkIngestCommands.RemoveSignatures(ex.Message), ex);
        }
        finally
        {
            await TryDropAsync(kusto, instances);
        }

        long unreferenced = Count(await kusto.QueryAsync(LongMemEvalPublication.UnreferencedTurnsQuery, cancellationToken));
        if (unreferenced > 0)
            await IngestInBulk.RunAsync(kusto, $"removing {unreferenced:N0} turns no question names any more", LongMemEvalPublication.RemoveUnreferencedTurnsCommand, log, cancellationToken);

        long questions = KustoTable.Read(await kusto.QueryAsync(LongMemEvalPublication.LoadedQuery, cancellationToken))
            .Where(row => row.Text("Flavor") == flavor.Id).Sum(row => (long)row.Int("Questions"));
        long allTurns = Count(await kusto.QueryAsync(LongMemEvalPublication.TurnCountQuery, cancellationToken));
        string summary = $"{flavor.Name}: {questions} questions loaded from revision {Short(file.Revision)}; {allTurns:N0} turns stored across every set.";
        log.Success(summary);
        return new Outcome(true, summary);
    }

    // A chunk of a few hundred questions: small enough that each upload and ingestion lands in seconds, large enough that a set of thousands
    // is a few dozen chunks. A long history fills a chunk by size before by count.
    private const int ChunkQuestions = 200;
    private const long ChunkChars = 64L * 1024 * 1024;

    // One chunk through the staging table into the live ones: turns before questions, so a chunk that stops leaves no question naming a missing session.
    private static async Task LoadChunkAsync(DataExplorerClient kusto, DataExplorerClient ingestion, LongMemEvalFlavor flavor, string revision,
        BenchmarkChunks.Chunk chunk, string folder, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string instances = LongMemEvalPublication.InstancesTable(flavor);
        string chunkFile = Path.Combine(folder, $"{flavor.Id}.chunk-{chunk.Number}.json");
        try
        {
            await File.WriteAllTextAsync(chunkFile, chunk.Json, cancellationToken);
            await kusto.ExecuteAsync($"removing any earlier {instances}", LongMemEvalPublication.DropStagingCommand(instances), cancellationToken);
            await kusto.ExecuteAsync($"creating {instances}", LongMemEvalPublication.CreateStagingCommand(instances, LongMemEvalPublication.InstancesSchema), cancellationToken);
            await kusto.ExecuteAsync($"letting {instances}.Instance hold a whole question", LongMemEvalPublication.InstanceEncodingCommand(flavor), cancellationToken);

            log.Step($"Chunk {chunk.Number}: uploading {chunk.QuestionIds.Count} questions");
            string blob = await UploadForIngestion.UploadAsync(ingestion, chunkFile, $"longmemeval-{flavor.Id}-{chunk.Number}-{Guid.NewGuid():N}.json", log, cancellationToken);
            await IngestInBulk.RunAsync(kusto, $"ingesting chunk {chunk.Number} into {instances}", LongMemEvalPublication.IngestCommand(flavor, blob), log, cancellationToken);
            long staged = Count(await kusto.QueryAsync(LongMemEvalPublication.StagedQuestionsQuery(flavor), cancellationToken));
            long expected = chunk.QuestionIds.Distinct(StringComparer.Ordinal).Count();
            if (staged != expected)
                throw new InvalidDataException($"Chunk {chunk.Number} staged {staged} questions of its {expected}; nothing of it was added.");

            var loadedAt = DateTimeOffset.UtcNow;
            for (int batch = 0; batch < Math.Max(1, flavor.Batches); batch++)
            {
                string pass = flavor.Batches > 1 ? $", pass {batch + 1} of {flavor.Batches}" : string.Empty;
                await IngestInBulk.RunAsync(kusto, $"adding chunk {chunk.Number}'s new sessions to {EveTables.Conversations}{pass}", LongMemEvalPublication.AppendNewTurnsCommand(flavor, batch, revision, loadedAt), log, cancellationToken);
                await IngestInBulk.RunAsync(kusto, $"adding chunk {chunk.Number}'s questions to {EveTables.Questions}{pass}", LongMemEvalPublication.AppendQuestionsCommand(flavor, batch, revision, loadedAt), log, cancellationToken);
            }
        }
        finally
        {
            try { File.Delete(chunkFile); } catch (IOException) { }
        }
    }

    // MemoryAgentBench's parquet file, ingested as parquet into a staging table of its own and read back a row at a time; the table is dropped after.
    private static async Task<System.Collections.Generic.IReadOnlyList<MemoryAgentBenchRow>> ReadMemoryAgentBenchAsync(
        DataExplorerClient kusto, DataExplorerClient ingestion, LongMemEvalFlavor flavor, string path, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string raw = MemoryAgentBenchStaging.RawTable(flavor);
        try
        {
            await kusto.ExecuteAsync($"removing any earlier {raw}", LongMemEvalPublication.DropStagingCommand(raw), cancellationToken);
            await kusto.ExecuteAsync($"creating {raw}", LongMemEvalPublication.CreateStagingCommand(raw, MemoryAgentBenchStaging.RawSchema), cancellationToken);
            await kusto.ExecuteAsync($"letting {raw}.Context hold a whole document", MemoryAgentBenchStaging.ContextEncodingCommand(flavor), cancellationToken);
            log.Step($"Uploading {flavor.FileName} for Data Explorer to read");
            string blob = await UploadForIngestion.UploadAsync(ingestion, path, $"memoryagentbench-{flavor.Id}-{Guid.NewGuid():N}.parquet", log, cancellationToken);
            await IngestInBulk.RunAsync(kusto, $"reading {flavor.FileName} into {raw}", MemoryAgentBenchStaging.IngestCommand(flavor, blob), log, cancellationToken);

            var keys = KustoTable.Read(await kusto.QueryAsync(MemoryAgentBenchStaging.KeysQuery(flavor), cancellationToken))
                .Select(row => row.Text("Key") ?? string.Empty).Where(key => key.Length > 0).ToArray();
            if (keys.Length == 0)
                throw new InvalidDataException($"Data Explorer read no rows from {flavor.FileName}.");
            var rows = new System.Collections.Generic.List<MemoryAgentBenchRow>(keys.Length);
            foreach (string key in keys)
            {
                var row = KustoTable.Read(await kusto.QueryAsync(MemoryAgentBenchStaging.RowQuery(flavor, key), cancellationToken)).FirstOrDefault();
                rows.Add(MemoryAgentBenchStaging.ReadRow(row));
                log.Detail($"{flavor.Name}: read row {rows.Count} of {keys.Length}, {rows[^1].Source}");
            }
            return rows;
        }
        finally
        {
            await TryDropAsync(kusto, raw);
        }
    }

    private static async Task TryDropAsync(DataExplorerClient kusto, string table)
    {
        try
        {
            await kusto.ExecuteAsync($"removing temporary table {table}", LongMemEvalPublication.DropStagingCommand(table), CancellationToken.None);
        }
        catch (Exception)
        {
            // Left for the next import, which drops it before it starts.
        }
    }

    private static string Spaced(string schema) => schema.Replace(",", ", ", StringComparison.Ordinal);

    private static string Short(string revision) => revision.Length > 12 ? revision[..12] : revision;

    internal static long Count(string response)
        => long.TryParse(DataExplorerTables.ReadCell(response, "Count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long count) ? count : -1;
}
