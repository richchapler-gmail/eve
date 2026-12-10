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

// Where a lexicon's files and converted rows are kept between its steps: the function app's own blob storage in Azure.
public interface ILexiconStore
{
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);

    Task FetchAsync(string url, string path, CancellationToken cancellationToken);

    Stream OpenRead(string path);

    Task WriteLinesAsync(string path, IEnumerable<string> lines, CancellationToken cancellationToken);
}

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

    private static readonly TimeSpan KustoTimeout = TimeSpan.FromMinutes(2);

    private readonly ILexiconStore _store;
    private readonly Func<string, CancellationToken, Task> _send;
    private readonly Func<string, CancellationToken, Task<string>> _command;
    private readonly Func<string, CancellationToken, Task<string>> _query;
    private readonly Func<CancellationToken, Task<string>> _ingestionResources;
    private readonly Action<string> _info;
    private readonly Action<string> _error;

    // send puts a job on the hub; command and query send to Data Explorer and answer the response text, throwing when it refuses;
    // ingestionResources asks the cluster's ingestion endpoint for the temporary storage it lends.
    public LoadLexicon(ILexiconStore store, Func<string, CancellationToken, Task> send, Func<string, CancellationToken, Task<string>> command,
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

    // Data Explorer as the function app's identity, a throttled command sent again; a refusal's text has any signature taken out.
    public static LoadLexicon Over(ILexiconStore store, Func<string, CancellationToken, Task> send, NonRetryingKustoClient kusto, NonRetryingKustoClient ingestion,
        Action<string> info, Action<string> error)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        ArgumentNullException.ThrowIfNull(ingestion);
        async Task<string> Send(Func<CancellationToken, Task<KustoReply>> call, CancellationToken token)
        {
            var reply = await KustoThrottle.SendAsync(call, token).ConfigureAwait(false);
            return reply.IsSuccess ? reply.Text
                : throw new InvalidOperationException($"Azure Data Explorer refused it ({reply.Status}): {BulkIngestCommands.RemoveSignatures(JsonKinds.Truncate(reply.Text, 400))}");
        }

        return new LoadLexicon(store, send,
            (command, token) => Send(attempt => kusto.CommandAsync(command, KustoTimeout, attempt), token),
            (query, token) => Send(attempt => kusto.QueryV1Async(query, KustoTimeout, attempt), token),
            token => Send(attempt => ingestion.CommandAsync(BulkIngestCommands.IngestionResourcesCommand, KustoTimeout, attempt), token),
            info, error);
    }

    public static string FunctionName(string action) => $"{action}_lexicon";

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

    // A file already kept is not fetched again: the store writes a file whole or not at all.
    public async Task<string> DownloadAsync(LexiconDefinition definition, CancellationToken cancellationToken)
    {
        foreach (var file in definition.Files)
        {
            string path = BlobPath(definition, file.Name);
            if (await _store.ExistsAsync(path, cancellationToken).ConfigureAwait(false))
                continue;
            _info($"{DownloadFunctionName}: {definition.Key}: fetching {file.Name}");
            await _store.FetchAsync(file.Url, path, cancellationToken).ConfigureAwait(false);
        }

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
