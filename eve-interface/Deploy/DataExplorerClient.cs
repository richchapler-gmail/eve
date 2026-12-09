using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Azure;
using maas.Data;


namespace maas.Deploy;

// Kusto control commands for the Azure Data Explorer database, the one deploy plane that is not ARM.
// It posts to /v1/rest/mgmt with a bearer token, matching Data/DataExplorerLogStore.cs.
public sealed class DataExplorerClient
{
    // One audience for every cluster, so no cluster's own URI is needed for a token.
    public const string KustoScope = "https://api.kusto.windows.net/.default";

    private static readonly HttpClient _httpClient = new();

    // Two commands at a time from this app, whatever Concurrent Deploys says: the Dev cluster refuses more with 429, and a row that ran out of retries stopped the
    // rows after it. eve-documentation/DECISIONS.md#platform-a-dev-cluster-takes-two-commands-at-once
    public const int CommandsAtOnce = 2;
    private static readonly SemaphoreSlim CommandSlots = new(CommandsAtOnce, CommandsAtOnce);

    // An ingestion, a guarded seed included, waits for the one ingestion slot as well: a one-node Dev cluster ingests about one at a time.
    private static readonly SemaphoreSlim IngestionSlot = new(1, 1);

    public static bool IsIngestion(string command)
        => command.TrimStart() is var text && (text.StartsWith(".set", StringComparison.Ordinal) || text.StartsWith(".append ", StringComparison.Ordinal));

    private readonly Uri _managementEndpoint;

    // A control command and a query are different verbs on different routes; the pre-flight checks a query,
    // so it needs this one.
    private readonly Uri _queryEndpoint;
    private readonly string _database;
    private readonly TokenCredential _credential;
    private readonly IDeployStepLog _log;

    public DataExplorerClient(string queryUri, string database, TokenCredential credential, IDeployStepLog log)
    {
        _managementEndpoint = new Uri($"{queryUri.TrimEnd('/')}/v1/rest/mgmt");
        _queryEndpoint = new Uri($"{queryUri.TrimEnd('/')}/v1/rest/query");
        _database = database;

        // Wrapped like the runtime stores; safe here because Kusto evaluates database roles server-side, so a cached token still sees a fresh `ingestors` grant.
        _credential = CachingTokenCredential.Wrap(credential);
        _log = log;
    }

    public async Task ExecuteAsync(string description, string command, CancellationToken cancellationToken)
    {
        _log.Detail(description);

        // A seed whose rows are already in place adds none, so it is counted first and skipped, a read rather than an ingestion the Dev cluster throttles; every
        // Deploy All drew a 429 on each seed.
        if (SeedQuery(command) is { } seed && await CountAsync(seed, cancellationToken) == 0)
        {
            _log.Detail($"{description}: nothing to add, so it was not run");
            return;
        }

        using var response = await SendAsync(command, cancellationToken);

        if ((int)response.StatusCode >= 400)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string failure = $"Kusto command failed with status {(int)response.StatusCode}: {description}. csl={command} response={body}";
            _log.Error(failure);
            throw new InvalidOperationException(failure);
        }
    }

    // The rows a plain .set-or-append would add, as a query; null for any other command, and for an async one, whose rows are counted elsewhere.
    public static string? SeedQuery(string command)
    {
        string text = command.TrimStart();
        if (!text.StartsWith(".set-or-append ", StringComparison.Ordinal) || text.StartsWith(".set-or-append async ", StringComparison.Ordinal))
            return null;
        int arrow = text.IndexOf("<|", StringComparison.Ordinal);
        return arrow < 0 ? null : text[(arrow + 2)..].Trim();
    }

    // How many rows a query returns, or null when it could not be counted, so a seed that cannot be counted still runs.
    private async Task<long?> CountAsync(string query, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await QueryAsync(query + "\n| count", cancellationToken));
            var rows = document.RootElement.GetProperty("Tables")[0].GetProperty("Rows");
            return rows.GetArrayLength() > 0 && rows[0][0].TryGetInt64(out long count) ? count : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    // Runs a read-only command and returns the raw response, or null on failure, because `.show` commands are skipped inside `.execute database script`.
    public async Task<string?> TryShowAsync(string command, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(command, cancellationToken);
        if ((int)response.StatusCode >= 400)
            return null;

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public async Task<string> ShowAsync(string command, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(command, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        if ((int)response.StatusCode >= 400)
            throw new InvalidOperationException(
                $"Kusto command failed with status {(int)response.StatusCode}: csl={command} response={body}");
        return body;
    }

    public async Task<string> QueryAsync(string query, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(_queryEndpoint, query, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if ((int)response.StatusCode >= 400)
            throw new InvalidOperationException(
                $"Kusto query failed with status {(int)response.StatusCode}: csl={query} response={body}");

        return body;
    }

    // Absent and unreadable are kept apart because absence licenses a create, and a create from a refused read would run `.create table` over a table holding rows.
    // See eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
    private enum SchemaRead
    {
        Matches,
        Drifted,
        Absent,
        Unreadable
    }

    // Raised when a table exists, does not match the declared schema, and cannot be reconciled without destroying data, so a step can report it as a decision for a person.
    public sealed class SchemaConflictException(string message) : InvalidOperationException(message);

    // Reconciles and never recreates: eve-documentation/DECISIONS.md#decision-permanent-resources-are-reported-never-replaced and eve-documentation/DECISIONS.md#decision-schema-changes-may-only-append.
    // Additive drift is the one exception because `.alter-merge` only appends: every existing column must keep its position and type, and anything else throws.
    public async Task EnsureTableAsync(string tableName, string schema, CancellationToken cancellationToken)
    {
        string expected = Normalize(schema);
        var (state, existing) = await ReadSchemaAsync(tableName, expected, cancellationToken);

        switch (state)
        {
            case SchemaRead.Matches:
                _log.Detail($"table {tableName} already matches the expected schema");
                return;

            case SchemaRead.Absent:
                await ExecuteAsync($"creating table {tableName}", $".create table {tableName} ({schema})", cancellationToken);
                return;

            // Never treated as absent: creating over a table we merely failed to read is the destructive
            // branch reached by the wrong route.
            case SchemaRead.Unreadable:
                throw new InvalidOperationException(
                    $"The schema of {tableName} in {_database} could not be read, so nothing is known about it. " +
                    "It is not being created, because creating over a table that exists and holds rows is the one " +
                    "outcome that cannot be undone. Confirm this identity can read the database, then re-run this step.");

            default:
                if (IsPureAddition(existing, expected))
                {
                    await ExecuteAsync(
                        $"adding columns to {tableName}",
                        $".alter-merge table {tableName} ({schema})",
                        cancellationToken);

                    return;
                }

                string rows = await DescribeRowCountAsync(tableName, cancellationToken);

                throw new SchemaConflictException(
                    $"Table {tableName} in {_database} exists and does not match the declared schema, and {rows}. " +
                    $"It has NOT been changed.{Environment.NewLine}" +
                    $"  existing: {existing}{Environment.NewLine}" +
                    $"  declared: {schema}{Environment.NewLine}" +
                    "This database is permanent, so the rows in this table are what Eve remembers and a deploy will not " +
                    "discard them to make a schema match. Columns added to the end are reconciled automatically because " +
                    "adding one touches no row; this difference is not that. Reconcile it by hand: either change the " +
                    "declared schema to the existing shape, or migrate the data and drop the table yourself if the loss " +
                    "is acceptable.");
        }
    }

    // True when the declared schema is the existing one plus columns on the end, compared as normalized tokens so whitespace is not drift.
    // Equal length returns false because identical schemas were handled by SchemaRead.Matches, so same-length lists differ inside.
    private static bool IsPureAddition(string? existing, string expected)
    {
        if (string.IsNullOrWhiteSpace(existing))
            return false;

        var before = SplitColumns(existing);
        var after = SplitColumns(expected);

        if (after.Length <= before.Length)
            return false;

        for (int i = 0; i < before.Length; i++)
        {
            if (!string.Equals(before[i], after[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static string[] SplitColumns(string schema)
        => schema
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(column => column.Replace(" ", string.Empty))
            .ToArray();

    // The table's schema as Kusto reports it, null when the table is absent; a schema that cannot be read throws rather than reading as absent.
    public async Task<string?> ReadExistingSchemaAsync(string tableName, CancellationToken cancellationToken)
    {
        var (state, existing) = await ReadSchemaAsync(tableName, string.Empty, cancellationToken);
        return state switch
        {
            SchemaRead.Absent => null,
            SchemaRead.Unreadable => throw new InvalidOperationException(
                $"The schema of {tableName} in {_database} could not be read, so nothing about it will be changed."),
            _ => existing
        };
    }

    private async Task<(SchemaRead State, string? Existing)> ReadSchemaAsync(
        string tableName,
        string expected,
        CancellationToken cancellationToken)
    {
        using var response = await SendAsync($".show table {tableName} cslschema", cancellationToken);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        // A 4xx is how absence arrives from a .show for a missing table, but only when it says so; a refusal is a different status and must not take the same branch.
        if ((int)response.StatusCode >= 400)
        {
            bool absent = response.StatusCode == HttpStatusCode.NotFound
                || body.Contains("EntityNotFound", StringComparison.OrdinalIgnoreCase)
                || body.Contains("could not be resolved", StringComparison.OrdinalIgnoreCase)
                || body.Contains("was not found", StringComparison.OrdinalIgnoreCase);

            return (absent ? SchemaRead.Absent : SchemaRead.Unreadable, null);
        }

        string? existing;

        try
        {
            using var document = JsonDocument.Parse(body);
            var rows = document.RootElement.GetProperty("Tables")[0].GetProperty("Rows");

            // Answered, parsed, and carrying no rows: the command succeeded and described no table.
            if (rows.GetArrayLength() == 0)
                return (SchemaRead.Absent, null);

            existing = rows[0][1].GetString();
        }
        catch
        {
            // A response we cannot parse says nothing about the table it describes.
            return (SchemaRead.Unreadable, null);
        }

        if (string.IsNullOrWhiteSpace(existing))
            return (SchemaRead.Unreadable, null);

        return (Normalize(existing) == expected ? SchemaRead.Matches : SchemaRead.Drifted, existing);
    }

    // Says an unknown number of rows when the count cannot be read, rather than implying zero and inviting the deletion this refuses.
    private async Task<string> DescribeRowCountAsync(string tableName, CancellationToken cancellationToken)
    {
        string? response = await TryShowAsync($".show table {tableName} details", cancellationToken);

        if (response == null)
            return "it holds an unknown number of rows, because the count could not be read";

        try
        {
            using var document = JsonDocument.Parse(response);
            var table = document.RootElement.GetProperty("Tables")[0];

            int column = -1;
            var columns = table.GetProperty("Columns");

            for (int i = 0; i < columns.GetArrayLength(); i++)
            {
                if (string.Equals(columns[i].GetProperty("ColumnName").GetString(), "TotalRowCount", StringComparison.OrdinalIgnoreCase))
                {
                    column = i;
                    break;
                }
            }

            var rows = table.GetProperty("Rows");

            if (column < 0 || rows.GetArrayLength() == 0)
                return "it holds an unknown number of rows, because the count could not be read";

            long count = rows[0][column].TryGetInt64(out long value) ? value : -1;

            return count switch
            {
                0 => "it is empty",
                < 0 => "it holds an unknown number of rows, because the count could not be read",
                _ => $"it holds {count:N0} row(s)"
            };
        }
        catch
        {
            return "it holds an unknown number of rows, because the count could not be read";
        }
    }

    private Task<HttpResponseMessage> SendAsync(string command, CancellationToken cancellationToken)
        => SendAsync(_managementEndpoint, command, cancellationToken);

    private async Task<HttpResponseMessage> SendAsync(Uri endpoint, string command, CancellationToken cancellationToken)
    {
        string payload = JsonSerializer.Serialize(new { db = _database, csl = command });

        // The first backoff absorbs the cluster's ingestion CapacityPolicy rejection, which is why back-to-back appends do not fail a deploy.
        return await KustoRetry.SendAsync(
            async token =>
            {
                var accessToken = await _credential.GetTokenAsync(new TokenRequestContext([KustoScope]), token);

                var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Token);

                // A slot is held for one attempt only, so a command waiting out its backoff leaves the slot to another.
                bool ingestion = IsIngestion(command);
                if (ingestion)
                    await IngestionSlot.WaitAsync(token);
                try
                {
                    await CommandSlots.WaitAsync(token);
                    try
                    {
                        return await _httpClient.SendAsync(request, token);
                    }
                    finally
                    {
                        CommandSlots.Release();
                    }
                }
                finally
                {
                    if (ingestion)
                        IngestionSlot.Release();
                }
            },
            KustoRetryPolicy.Deploy,
            onRetry: (attempt, status, wait) => _log.Detail(
                $"Kusto command returned {(int)status}; retrying attempt {attempt + 1}/{KustoRetryPolicy.Deploy.MaxAttempts} after {wait.TotalSeconds:0}s"),
            cancellationToken: cancellationToken);
    }

    private static string Normalize(string schema)
        => new(schema.Where(character => !char.IsWhiteSpace(character)).ToArray());
}
