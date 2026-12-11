using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// One step asked of one lexicon, as it waits on the lexicon-jobs hub: download, stage or import, and who asked, for Logs.
public sealed record LexiconJob(string Action, string Lexicon, string? RequestedBy);

// Private, run by an MCP tool: download_lexicon, stage_lexicon and import_lexicon each send a job to the lexicon-jobs hub and answer at once,
// since a download can outlast any call; run_lexicon_job does the step and writes how it went to Logs under import.
// eve-documentation/DECISIONS.md#decision-a-lexicon-step-runs-from-its-own-event-hub
public sealed class LoadLexicon
{
    public const string DownloadFunctionName = LexiconDefinitions.DownloadFunctionName;
    public const string StageFunctionName = LexiconDefinitions.StageFunctionName;
    public const string ImportFunctionName = LexiconDefinitions.ImportFunctionName;
    public const string RunJobFunctionName = "run_lexicon_job";
    public const string ContainerName = "lexicons";
    public const string LexiconField = "lexicon";

    public const string Download = "download";
    public const string Stage = "stage";
    public const string Import = "import";
    public static readonly IReadOnlyList<string> Actions = [Download, Stage, Import];

    private readonly IDownloadStore _store;
    private readonly Func<string, CancellationToken, Task> _send;
    private readonly Func<string, CancellationToken, Task<string>> _command;
    private readonly Func<string, CancellationToken, Task<string>> _query;
    private readonly Func<CancellationToken, Task<string>> _ingestionResources;
    private readonly Action<string> _info;
    private readonly Action<string> _error;

    // send puts a job on the hub; command and query send to Data Explorer and answer the response text, throwing when it refuses;
    // ingestionResources asks the cluster's ingestion endpoint for the temporary storage it lends.
    public LoadLexicon(IDownloadStore store, Func<string, CancellationToken, Task> send, Func<string, CancellationToken, Task<string>> command,
        Func<string, CancellationToken, Task<string>> query, Func<CancellationToken, Task<string>> ingestionResources, Action<string> info, Action<string> error)
    {
        _store = store;
        _send = send;
        _command = command;
        _query = query;
        _ingestionResources = ingestionResources;
        _info = info;
        _error = error;
    }

    public static LoadLexicon Over(IDownloadStore store, Func<string, CancellationToken, Task> send, DataExplorerCalls kusto, Action<string> info, Action<string> error)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        return new LoadLexicon(store, send, kusto.Command, kusto.Query, kusto.IngestionResources, info, error);
    }

    public static string FunctionName(string action) => $"{action}_lexicon";

    // Download, stage and import of one lexicon share a claim, since each reads what the one before it writes.
    public static string ClaimName(LexiconDefinition definition) => $"lexicon-{definition.Key.ToLowerInvariant()}";

    public static string BlobPath(LexiconDefinition definition, string file) => $"{definition.Key.ToLowerInvariant()}/{file}";

    // The job a tool's call asks for; a lexicon not in LexiconDefinitions is refused before anything is sent.
    public static LexiconJob Request(string action, JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!Actions.Contains(action))
            throw new ArgumentException($"{action} is not a lexicon step; the steps are {string.Join(", ", Actions)}.");
        string? named = JsonKinds.StringOrNull(body[LexiconField]);
        var definition = LexiconDefinitions.Find(named)
            ?? throw new ArgumentException($"{(string.IsNullOrWhiteSpace(named) ? "No lexicon was named" : $"{named} is not a lexicon eve knows")}; name one of {LexiconDefinitions.Keys}.");
        return new LexiconJob(action, definition.Key, JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]));
    }

    public static string Serialize(LexiconJob job) => JsonSerializer.Serialize(job);

    public static LexiconJob? Parse(string message)
    {
        try { return JsonSerializer.Deserialize<LexiconJob>(message); }
        catch (JsonException) { return null; }
    }

    public static string Started(LexiconJob job) => job.Action switch
    {
        Download => $"Started downloading {job.Lexicon}; it runs in Azure, and read_logs with type import shows how far it has got. stage_lexicon comes next.",
        Stage => $"Started staging {job.Lexicon}; it runs in Azure, and read_logs with type import shows how far it has got. import_lexicon comes next.",
        _ => $"Started importing {job.Lexicon}; it runs in Azure, and read_logs with type import shows when its words are in."
    };

    public async Task<JsonNode?> StartAsync(string action, JsonObject body, CancellationToken cancellationToken)
    {
        var job = Request(action, body);
        await _send(Serialize(job), cancellationToken).ConfigureAwait(false);
        _info($"{FunctionName(job.Action)}: {job.Lexicon} sent to run{(job.RequestedBy is { } by ? $" for {by}" : string.Empty)}");
        return JsonValue.Create(Started(job));
    }

    // A failure is written to Logs and not thrown, so a 3 GB download is never run again unasked.
    public async Task RunAsync(string message, CancellationToken cancellationToken)
    {
        var job = Parse(message);
        var definition = LexiconDefinitions.Find(job?.Lexicon);
        if (job is null || definition is null || !Actions.Contains(job.Action))
        {
            _error($"{RunJobFunctionName}: a message that names no known lexicon step was dropped");
            return;
        }

        string name = FunctionName(job.Action);
        try
        {
            await using var claim = await _store.TryClaimAsync(ClaimName(definition), cancellationToken).ConfigureAwait(false);
            if (claim is null)
            {
                _info($"{name}: {definition.Key} has a step running already, so this one was not started; ask again once it finishes");
                return;
            }

            string done = job.Action switch
            {
                Download => await DownloadAsync(definition, cancellationToken).ConfigureAwait(false),
                Stage => await StageAsync(definition, cancellationToken).ConfigureAwait(false),
                _ => await ImportAsync(definition, cancellationToken).ConfigureAwait(false)
            };
            _info($"{name}: {done}");
        }
        catch (Exception exception)
        {
            _error($"{name}: {definition.Key} failed: {BulkIngestCommands.RemoveSignatures(exception.Message)}");
        }
    }

    // A file is fetched only when its source has changed since the copy kept, and the rows are made again only when a file was fetched.
    // eve-documentation/DECISIONS.md#decision-a-download-is-kept-in-storage-and-fetched-again-only-when-its-source-changes
    public async Task<string> DownloadAsync(LexiconDefinition definition, CancellationToken cancellationToken)
    {
        int fetched = 0;
        foreach (var file in definition.Files)
            if (await KeepDownloads.FetchIfChangedAsync(_store, file.Url, BlobPath(definition, file.Name), line => _info($"{DownloadFunctionName}: {definition.Key}: {line}"), cancellationToken).ConfigureAwait(false))
                fetched++;
        if (fetched == 0 && await _store.ExistsAsync(BlobPath(definition, definition.RowsFile), cancellationToken).ConfigureAwait(false))
            return $"{definition.Key} is current: its source has not changed since it was downloaded, so nothing was fetched or converted";

        _info($"{DownloadFunctionName}: {definition.Key}: converting");
        var rows = await Task.Run(() => definition.Convert(file =>
            new LexiconReadProgress(_store.OpenRead(BlobPath(definition, file)), file, line => _info($"{DownloadFunctionName}: {definition.Key}: {line}"))), cancellationToken).ConfigureAwait(false);
        await _store.WriteLinesAsync(BlobPath(definition, definition.RowsFile), rows.Select(LexiconDefinitions.RowLine), cancellationToken).ConfigureAwait(false);
        return $"{definition.Key} downloaded and converted, {rows.Count:N0} word and part rows";
    }

    // Into a staging table of its own, so the words fnParse reads are never half a list; the rows go through the cluster's own temporary
    // storage, since eve's storage account takes no traffic from outside her network.
    public async Task<string> StageAsync(LexiconDefinition definition, CancellationToken cancellationToken)
    {
        string rows = BlobPath(definition, definition.RowsFile);
        if (!await _store.ExistsAsync(rows, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException($"{definition.Key} has not been downloaded; download_lexicon first.");

        await _command(LexiconDefinitions.DropStagingCommand(definition), cancellationToken).ConfigureAwait(false);
        await _command(LexiconDefinitions.CreateStagingCommand(definition), cancellationToken).ConfigureAwait(false);
        string resources = await _ingestionResources(cancellationToken).ConfigureAwait(false);
        string address;
        await using (var source = _store.OpenRead(rows))
            address = await UploadToIngestionStorage.UploadAsync(resources, source, null, definition.RowsFile, $"{definition.Key.ToLowerInvariant()}-{Guid.NewGuid():N}.jsonl",
                line => _info($"{StageFunctionName}: {definition.Key}: {line}"), cancellationToken).ConfigureAwait(false);
        await FollowDataExplorerOperation.RunAsync(_command, $"{StageFunctionName}: ingesting {definition.Key}",
            LexiconDefinitions.IngestCommand(definition, address), _info, cancellationToken).ConfigureAwait(false);
        return $"{definition.Key} staged, {await StagedCountAsync(definition, cancellationToken).ConfigureAwait(false):N0} rows in {definition.StagingTable}";
    }

    // The staged rows replace the table whole, then the staging table goes.
    public async Task<string> ImportAsync(LexiconDefinition definition, CancellationToken cancellationToken)
    {
        long staged;
        try { staged = await StagedCountAsync(definition, cancellationToken).ConfigureAwait(false); }
        catch (InvalidOperationException) { staged = 0; }
        if (staged == 0)
            throw new InvalidOperationException($"{definition.Key} has nothing staged; stage_lexicon first.");

        await FollowDataExplorerOperation.RunAsync(_command, $"{ImportFunctionName}: publishing {definition.Table}",
            LexiconDefinitions.PublishCommand(definition), _info, cancellationToken).ConfigureAwait(false);
        await _command(LexiconDefinitions.DropStagingCommand(definition), cancellationToken).ConfigureAwait(false);
        return $"{definition.Key} imported, {staged:N0} rows in {definition.Table}";
    }

    private async Task<long> StagedCountAsync(LexiconDefinition definition, CancellationToken cancellationToken)
    {
        string text = await _query(LexiconDefinitions.StagedCountQuery(definition), cancellationToken).ConfigureAwait(false);
        var row = KustoTable.Read(text).FirstOrDefault();
        return long.TryParse(row.Text("Count"), out long count) ? count : 0;
    }
}
