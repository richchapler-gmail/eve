using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// One step asked of one benchmark set, as it waits on the benchmark-jobs hub: download, import or stage, and who asked, for Logs.
public sealed record BenchmarkJob(string Action, string Set, string? RequestedBy);

// Private, run by an MCP tool: download_benchmark, import_benchmark and stage_benchmark each send a job to the benchmark-jobs hub and answer at
// once, since a set can outlast any call; run_benchmark_job does the step and writes how it went to Logs under import. A set's files are kept
// in the benchmarks container and fetched again only when their source changes, so the desktop's folder is not needed.
// eve-documentation/DECISIONS.md#decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes
public sealed class LoadBenchmark
{
    public const string DownloadFunctionName = BenchmarkFiles.DownloadFunctionName;
    public const string ImportFunctionName = BenchmarkFiles.ImportFunctionName;
    public const string StageFunctionName = BenchmarkFiles.StageFunctionName;
    public const string RunJobFunctionName = "run_benchmark_job";
    public const string SetField = "set";

    public const string Download = "download";
    public const string Import = "import";
    public const string Stage = "stage";
    public static readonly IReadOnlyList<string> Actions = [Download, Import, Stage];

    // A few hundred questions a chunk: each upload and ingestion lands in seconds, and a set of thousands is a few dozen chunks.
    private const int ChunkQuestions = 200;
    private const long ChunkChars = 64L * 1024 * 1024;

    private readonly IDownloadStore _store;
    private readonly Func<string, CancellationToken, Task> _send;
    private readonly DataExplorerCalls _kusto;
    private readonly Action<string> _info;
    private readonly Action<string> _error;

    public LoadBenchmark(IDownloadStore store, Func<string, CancellationToken, Task> send, DataExplorerCalls kusto, Action<string> info, Action<string> error)
    {
        _store = store;
        _send = send;
        _kusto = kusto;
        _info = info;
        _error = error;
    }

    public static string FunctionName(string action) => $"{action}_benchmark";

    // Download, import and stage of one set share a claim, since each reads what the one before it writes.
    public static string ClaimName(LongMemEvalFlavor flavor) => $"benchmark-{flavor.Id}";

    // The job a tool's call asks for; a set not in LongMemEvalPublication.Flavors is refused before anything is sent.
    public static BenchmarkJob Request(string action, JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!Actions.Contains(action))
            throw new ArgumentException($"{action} is not a benchmark step; the steps are {string.Join(", ", Actions)}.");
        string? named = JsonKinds.StringOrNull(body[SetField]);
        var flavor = BenchmarkFiles.Find(named)
            ?? throw new ArgumentException($"{(string.IsNullOrWhiteSpace(named) ? "No benchmark set was named" : $"{named} is not a benchmark set eve knows")}; name one of {string.Join(", ", BenchmarkFiles.Ids)}.");
        return new BenchmarkJob(action, flavor.Id, JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]));
    }

    public static string Serialize(BenchmarkJob job) => JsonSerializer.Serialize(job);

    public static BenchmarkJob? Parse(string message)
    {
        try { return JsonSerializer.Deserialize<BenchmarkJob>(message); }
        catch (JsonException) { return null; }
    }

    public static string Started(BenchmarkJob job)
    {
        string title = BenchmarkFiles.Find(job.Set)?.Title ?? job.Set;
        return job.Action switch
        {
            Download => $"Started downloading {title}; it runs in Azure, and read_logs with type import shows how far it has got. import_benchmark comes next.",
            Import => $"Started importing {title}; it runs in Azure, and read_logs with type import shows how far it has got. stage_benchmark comes next.",
            _ => $"Started staging {title}; it runs in Azure, and read_logs with type import shows when its questions are ready to play."
        };
    }

    public async Task<JsonNode?> StartAsync(string action, JsonObject body, CancellationToken cancellationToken)
    {
        var job = Request(action, body);
        await _send(Serialize(job), cancellationToken).ConfigureAwait(false);
        _info($"{FunctionName(job.Action)}: {job.Set} sent to run{(job.RequestedBy is { } by ? $" for {by}" : string.Empty)}");
        return JsonValue.Create(Started(job));
    }

    // A failure is written to Logs and not thrown, so a long download is never run again unasked.
    public async Task RunAsync(string message, CancellationToken cancellationToken)
    {
        var job = Parse(message);
        var flavor = BenchmarkFiles.Find(job?.Set);
        if (job is null || flavor is null || !Actions.Contains(job.Action))
        {
            _error($"{RunJobFunctionName}: a message that names no known benchmark step was dropped");
            return;
        }

        string name = FunctionName(job.Action);
        try
        {
            await using var claim = await _store.TryClaimAsync(ClaimName(flavor), cancellationToken).ConfigureAwait(false);
            if (claim is null)
            {
                _info($"{name}: {flavor.Title} has a step running already, so this one was not started; ask again once it finishes");
                return;
            }

            string done = job.Action switch
            {
                Download => await DownloadAsync(flavor, cancellationToken).ConfigureAwait(false),
                Import => await ImportAsync(flavor, cancellationToken).ConfigureAwait(false),
                _ => await StageAsync(flavor, cancellationToken).ConfigureAwait(false)
            };
            _info($"{name}: {done}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _error($"{name}: {flavor.Title} failed: {BulkIngestCommands.RemoveSignatures(exception.Message)}");
        }
    }

    // Each file is fetched only when its source has changed since the copy kept.
    public async Task<string> DownloadAsync(LongMemEvalFlavor flavor, CancellationToken cancellationToken)
    {
        var files = BenchmarkFiles.Files(flavor);
        int fetched = 0;
        foreach (var file in files)
            if (await KeepDownloads.FetchIfChangedAsync(_store, file.Url, file.Path, line => _info($"{DownloadFunctionName}: {flavor.Title}: {line}"), cancellationToken).ConfigureAwait(false))
                fetched++;
        return fetched == 0
            ? $"{flavor.Title} is current: its source has not changed since it was downloaded, so nothing was fetched"
            : $"{flavor.Title} downloaded, {fetched} of {files.Count} files fetched and the rest current";
    }

    // Into Questions and Conversations beside every other benchmark's a chunk at a time, as the desktop's Import loads them, so a stopped
    // import resumes from the questions already loaded; a set Data Explorer already holds from these files is left as it is.
    public async Task<string> ImportAsync(LongMemEvalFlavor flavor, CancellationToken cancellationToken)
    {
        foreach (var file in BenchmarkFiles.Files(flavor))
            if (!await _store.ExistsAsync(file.Path, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException($"{flavor.Title} has not been downloaded; download_benchmark first.");
        var main = await _store.ReadKeptAsync(BenchmarkFiles.Files(flavor)[0].Path, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"{flavor.Title} has not been downloaded; download_benchmark first.");
        string revision = Revision(flavor, main);

        await _kusto.Command($".create-merge table {EveTables.Questions} ({Spaced(LongMemEvalPublication.ExpectedQuestionsSchema)})", cancellationToken).ConfigureAwait(false);
        await _kusto.Command($".create-merge table {EveTables.Conversations} ({Spaced(LongMemEvalPublication.ExpectedTurnsSchema)})", cancellationToken).ConfigureAwait(false);

        string upload = await LoadedFileAsync(flavor, main, cancellationToken).ConfigureAwait(false);
        int questions;
        await using (var counted = _store.OpenRead(upload))
            questions = await LongMemEvalLocalFiles.CountQuestionsAsync(counted, cancellationToken).ConfigureAwait(false);
        if (questions <= 0)
            throw new InvalidDataException($"{flavor.Title} holds no questions.");

        var stored = KustoTable.Read(await _kusto.Query(LongMemEvalPublication.LoadedQuery, cancellationToken).ConfigureAwait(false))
            .Select(row => (row.Text("Flavor") ?? string.Empty, row.Text("Revision") ?? string.Empty, row.Int("Questions")))
            .ToArray();
        long turns = Count(await _kusto.Query(LongMemEvalPublication.TurnCountQuery, cancellationToken).ConfigureAwait(false));
        var kept = new LongMemEvalLocalFile(revision, 0, questions, main.WrittenAt);
        if (LongMemEvalPublication.LoadNeeded(kept, stored, flavor, turns) is not { } reason)
            return $"{flavor.Title} is already loaded from revision {Short(revision)}, {questions} questions; nothing to do";

        _info($"{ImportFunctionName}: {flavor.Title}: loading because {reason}");
        string instances = LongMemEvalPublication.InstancesTable(flavor);
        try
        {
            // Another revision's questions go first, so the set never holds two at once; this revision's stay, and the chunks skip them.
            if (stored.Any(row => row.Item1 == flavor.Id && row.Item2 != revision))
                await FollowAsync($"removing {flavor.Title}'s questions from an earlier revision", LongMemEvalPublication.RemoveQuestionsCommand(flavor), cancellationToken).ConfigureAwait(false);

            var loaded = KustoTable.Read(await _kusto.Query(LongMemEvalPublication.LoadedQuestionIdsQuery(flavor, revision), cancellationToken).ConfigureAwait(false))
                .Select(row => row.Text("QuestionId") ?? string.Empty).ToHashSet(StringComparer.Ordinal);
            if (loaded.Count > 0)
                _info($"{ImportFunctionName}: {flavor.Title}: {loaded.Count} of {questions} questions already loaded; carrying on from there");

            await using (var stream = _store.OpenRead(upload))
                await foreach (var chunk in BenchmarkChunks.SplitAsync(stream, loaded, ChunkQuestions, ChunkChars, cancellationToken).ConfigureAwait(false))
                {
                    await LoadChunkAsync(flavor, revision, chunk, cancellationToken).ConfigureAwait(false);
                    loaded.UnionWith(chunk.QuestionIds);
                    _info($"{ImportFunctionName}: {flavor.Title}: chunk {chunk.Number}, {loaded.Count} of {questions} questions loaded");
                }

            long inQuestions = Count(await _kusto.Query(
                $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor.Id)} and Revision == {KustoText.Quote(revision)} | summarize Count = count_distinct(QuestionId)",
                cancellationToken).ConfigureAwait(false));
            if (inQuestions != questions)
                throw new InvalidDataException($"{EveTables.Questions} holds {inQuestions} of {flavor.Title}'s {questions} questions; import again to load the rest.");
        }
        finally
        {
            await TryDropAsync(instances).ConfigureAwait(false);
        }

        long unreferenced = Count(await _kusto.Query(LongMemEvalPublication.UnreferencedTurnsQuery, cancellationToken).ConfigureAwait(false));
        if (unreferenced > 0)
            await FollowAsync($"removing {unreferenced:N0} turns no question names any more", LongMemEvalPublication.RemoveUnreferencedTurnsCommand, cancellationToken).ConfigureAwait(false);

        long allTurns = Count(await _kusto.Query(LongMemEvalPublication.TurnCountQuery, cancellationToken).ConfigureAwait(false));
        return $"{flavor.Title}: {questions} questions loaded from revision {Short(revision)}; {allTurns:N0} turns stored across every set";
    }

    // Each question not yet staged written into StagedBenchmarkTurns a pass at a time, all in Data Explorer, as the desktop's Stage does.
    public async Task<string> StageAsync(LongMemEvalFlavor flavor, CancellationToken cancellationToken)
    {
        long total = Count(await _kusto.Query(StagedBenchmarkTurns.QuestionCountQuery(flavor.Id), cancellationToken).ConfigureAwait(false));
        if (total <= 0)
            throw new InvalidOperationException($"{flavor.Title} has no questions in {EveTables.Questions}; import_benchmark first.");

        long ready = Count(await _kusto.Query(StagedBenchmarkTurns.ReadyQuery(flavor.Id), cancellationToken).ConfigureAwait(false));
        var stagedAt = DateTimeOffset.UtcNow;
        for (int pass = 0; pass < StagedBenchmarkTurns.Passes && ready < total; pass++)
        {
            await FollowAsync($"staging {flavor.Title}, pass {pass + 1} of {StagedBenchmarkTurns.Passes}", StagedBenchmarkTurns.StageCommand(flavor.Id, pass, stagedAt), cancellationToken).ConfigureAwait(false);
            ready = Count(await _kusto.Query(StagedBenchmarkTurns.ReadyQuery(flavor.Id), cancellationToken).ConfigureAwait(false));
            _info($"{StageFunctionName}: {flavor.Title}: {StagedBenchmarkTurns.ReadyLine(ready, total)}");
        }
        return $"{flavor.Title}: {StagedBenchmarkTurns.ReadyLine(ready, total)}";
    }

    // BEAM is read at a fixed commit, which is its revision; any other set's is the version its main file was fetched at.
    public static string Revision(LongMemEvalFlavor flavor, KeptVersion main)
    {
        ArgumentNullException.ThrowIfNull(flavor);
        ArgumentNullException.ThrowIfNull(main);
        if (flavor.Benchmark == BEAMConversion.Benchmark)
            return BEAMConversion.Commit;
        return (main.Tag ?? main.WrittenAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Trim('"');
    }

    // The file the chunks are cut from: LongMemEval's own as served, or another benchmark's rewrite, made again only when its files are newer.
    private async Task<string> LoadedFileAsync(LongMemEvalFlavor flavor, KeptVersion main, CancellationToken cancellationToken)
    {
        if (!flavor.IsConverted)
            return BenchmarkFiles.MainPath(flavor);

        string loadedPath = BenchmarkFiles.LoadedPath(flavor);
        var loaded = await _store.ReadKeptAsync(loadedPath, cancellationToken).ConfigureAwait(false);
        if (loaded is not null && loaded.WrittenAt >= main.WrittenAt)
            return loadedPath;

        _info($"{ImportFunctionName}: {flavor.Title}: rewriting it as LongMemEval instances");
        int written;
        try
        {
            await using var target = await _store.OpenWriteAsync(loadedPath, cancellationToken).ConfigureAwait(false);
            written = flavor.Benchmark switch
            {
                MemoryAgentBenchConversion.Benchmark => await BenchmarkChunks.WriteInstancesAsync(MemoryAgentBenchInstancesAsync(flavor, cancellationToken), target, cancellationToken).ConfigureAwait(false),
                BEAMConversion.Benchmark => await BenchmarkChunks.WriteInstancesAsync(BEAMInstancesAsync(flavor, cancellationToken), target, cancellationToken).ConfigureAwait(false),
                PerLTQAConversion.Benchmark => await BenchmarkChunks.WriteInstancesAsync(PerLTQAConversion.Instances(
                    await ReadTextAsync(BenchmarkFiles.CompanionPath(flavor), cancellationToken).ConfigureAwait(false),
                    await ReadTextAsync(BenchmarkFiles.MainPath(flavor), cancellationToken).ConfigureAwait(false)), target, cancellationToken).ConfigureAwait(false),
                _ => await BenchmarkChunks.WriteInstancesAsync(LoCoMoConversion.Convert(await ReadTextAsync(BenchmarkFiles.MainPath(flavor), cancellationToken).ConfigureAwait(false))
                    .OfType<JsonObject>(), target, cancellationToken).ConfigureAwait(false)
            };
        }
        catch (Exception)
        {
            // A rewrite cut short is committed as far as it got and would read as current; an empty file reads as nothing kept.
            await (await _store.OpenWriteAsync(loadedPath, CancellationToken.None).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _info($"{ImportFunctionName}: {flavor.Title}: {written} questions in {flavor.LoadedFileName}");
        return loadedPath;
    }

    // A scale's conversations read a pair of files at a time, in conversation order, so only one conversation is held at once.
    private async IAsyncEnumerable<JsonObject> BEAMInstancesAsync(LongMemEvalFlavor flavor, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var files = BenchmarkFiles.Files(flavor);
        string scale = BEAMConversion.Scales[flavor.Id];
        for (int index = 0; index + 1 < files.Count; index += 2)
        {
            string chat = await ReadTextAsync(files[index].Path, cancellationToken).ConfigureAwait(false);
            string questions = await ReadTextAsync(files[index + 1].Path, cancellationToken).ConfigureAwait(false);
            foreach (var instance in BEAMConversion.Instances(index / 2 + 1, chat, questions, scale))
                yield return instance;
        }
    }

    // MemoryAgentBench's parquet file, read by Data Explorer into a staging table of its own and rewritten a row at a time as it is read
    // back, so only one document is held at once; the table goes after.
    private async IAsyncEnumerable<JsonObject> MemoryAgentBenchInstancesAsync(LongMemEvalFlavor flavor, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string raw = MemoryAgentBenchStaging.RawTable(flavor);
        string questionType = MemoryAgentBenchConversion.Parts[flavor.Id].QuestionType;
        try
        {
            await _kusto.Command(LongMemEvalPublication.DropStagingCommand(raw), cancellationToken).ConfigureAwait(false);
            await _kusto.Command(LongMemEvalPublication.CreateStagingCommand(raw, MemoryAgentBenchStaging.RawSchema), cancellationToken).ConfigureAwait(false);
            await _kusto.Command(MemoryAgentBenchStaging.ContextEncodingCommand(flavor), cancellationToken).ConfigureAwait(false);
            string address = await UploadAsync(BenchmarkFiles.MainPath(flavor), flavor.FileName, $"memoryagentbench-{flavor.Id}-{Guid.NewGuid():N}.parquet", cancellationToken).ConfigureAwait(false);
            await FollowAsync($"reading {flavor.FileName} into {raw}", MemoryAgentBenchStaging.IngestCommand(flavor, address), cancellationToken).ConfigureAwait(false);

            var keys = KustoTable.Read(await _kusto.Query(MemoryAgentBenchStaging.KeysQuery(flavor), cancellationToken).ConfigureAwait(false))
                .Select(row => row.Text("Key") ?? string.Empty).Where(key => key.Length > 0).ToArray();
            if (keys.Length == 0)
                throw new InvalidDataException($"Data Explorer read no rows from {flavor.FileName}.");
            for (int index = 0; index < keys.Length; index++)
            {
                var row = KustoTable.Read(await _kusto.Query(MemoryAgentBenchStaging.RowQuery(flavor, keys[index]), cancellationToken).ConfigureAwait(false)).FirstOrDefault();
                foreach (var instance in MemoryAgentBenchConversion.Instances(MemoryAgentBenchStaging.ReadRow(row), index, questionType))
                    yield return instance;
            }
        }
        finally
        {
            await TryDropAsync(raw).ConfigureAwait(false);
        }
    }

    // One chunk through the set's staging table into the live ones: turns before questions, so a chunk that stops leaves no question naming
    // a missing session.
    private async Task LoadChunkAsync(LongMemEvalFlavor flavor, string revision, BenchmarkChunks.Chunk chunk, CancellationToken cancellationToken)
    {
        string instances = LongMemEvalPublication.InstancesTable(flavor);
        await _kusto.Command(LongMemEvalPublication.DropStagingCommand(instances), cancellationToken).ConfigureAwait(false);
        await _kusto.Command(LongMemEvalPublication.CreateStagingCommand(instances, LongMemEvalPublication.InstancesSchema), cancellationToken).ConfigureAwait(false);
        await _kusto.Command(LongMemEvalPublication.InstanceEncodingCommand(flavor), cancellationToken).ConfigureAwait(false);

        string resources = await _kusto.IngestionResources(cancellationToken).ConfigureAwait(false);
        byte[] json = Encoding.UTF8.GetBytes(chunk.Json);
        string address;
        await using (var source = new MemoryStream(json))
            address = await UploadToIngestionStorage.UploadAsync(resources, source, json.Length, $"chunk {chunk.Number}", $"longmemeval-{flavor.Id}-{chunk.Number}-{Guid.NewGuid():N}.json",
                line => _info($"{ImportFunctionName}: {flavor.Title}: {line}"), cancellationToken).ConfigureAwait(false);
        await FollowAsync($"ingesting chunk {chunk.Number} into {instances}", LongMemEvalPublication.IngestCommand(flavor, address), cancellationToken).ConfigureAwait(false);

        long staged = Count(await _kusto.Query(LongMemEvalPublication.StagedQuestionsQuery(flavor), cancellationToken).ConfigureAwait(false));
        long expected = chunk.QuestionIds.Distinct(StringComparer.Ordinal).Count();
        if (staged != expected)
            throw new InvalidDataException($"Chunk {chunk.Number} staged {staged} questions of its {expected}; nothing of it was added.");

        var loadedAt = DateTimeOffset.UtcNow;
        for (int batch = 0; batch < Math.Max(1, flavor.Batches); batch++)
        {
            string pass = flavor.Batches > 1 ? $", pass {batch + 1} of {flavor.Batches}" : string.Empty;
            await FollowAsync($"adding chunk {chunk.Number}'s new sessions to {EveTables.Conversations}{pass}", LongMemEvalPublication.AppendNewTurnsCommand(flavor, batch, revision, loadedAt), cancellationToken).ConfigureAwait(false);
            await FollowAsync($"adding chunk {chunk.Number}'s questions to {EveTables.Questions}{pass}", LongMemEvalPublication.AppendQuestionsCommand(flavor, batch, revision, loadedAt), cancellationToken).ConfigureAwait(false);
        }
    }

    // A kept file put into the cluster's own temporary storage, since eve's storage account takes no traffic from outside her network.
    private async Task<string> UploadAsync(string path, string name, string blobName, CancellationToken cancellationToken)
    {
        string resources = await _kusto.IngestionResources(cancellationToken).ConfigureAwait(false);
        await using var source = _store.OpenRead(path);
        return await UploadToIngestionStorage.UploadAsync(resources, source, null, name, blobName, line => _info($"{ImportFunctionName}: {line}"), cancellationToken).ConfigureAwait(false);
    }

    private Task FollowAsync(string description, string command, CancellationToken cancellationToken)
        => FollowDataExplorerOperation.RunAsync(_kusto.Command, description, command, line => _info($"{ImportFunctionName}: {line}"), cancellationToken);

    private async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        await using var source = _store.OpenRead(path);
        using var reader = new StreamReader(source, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task TryDropAsync(string table)
    {
        try { await _kusto.Command(LongMemEvalPublication.DropStagingCommand(table), CancellationToken.None).ConfigureAwait(false); }
        catch (InvalidOperationException) { } // left for the next import, which drops it before it starts
    }

    private static long Count(string response)
        => long.TryParse(KustoTable.Read(response).FirstOrDefault().Text("Count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long count) ? count : -1;

    private static string Spaced(string schema) => schema.Replace(",", ", ", StringComparison.Ordinal);

    private static string Short(string revision) => revision.Length > 12 ? revision[..12] : revision;
}
