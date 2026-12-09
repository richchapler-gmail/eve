using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Azure;
using maas.Diagnostics;

namespace maas.Data;

public sealed class KustoStore
{
    private static readonly HttpClient HttpClient = new();

    private readonly Uri _queryEndpoint;
    private readonly Uri _managementEndpoint;
    private readonly string _database;
    private readonly TokenCredential _credential;
    private readonly AppLog? _log;

    public KustoStore(string queryUri, string database, TokenCredential credential, AppLog? log = null)
    {
        string root = queryUri.TrimEnd('/');
        _queryEndpoint = new Uri(root + "/v2/rest/query");
        _managementEndpoint = new Uri(root + "/v1/rest/mgmt");
        _database = database;
        _credential = CachingTokenCredential.Wrap(credential);
        _log = log;
    }

    public async Task<string> QueryAsync(string csl, CancellationToken cancellationToken)
    {
        string payload = JsonSerializer.Serialize(new { db = _database, csl });
        using var response = await SendAsync(_queryEndpoint, payload, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Data Explorer query failed: {(int)response.StatusCode} {response.ReasonPhrase}. {body}");

        return body;
    }

    public async Task ExecuteCommandAsync(string command, CancellationToken cancellationToken)
    {
        string payload = JsonSerializer.Serialize(new { db = _database, csl = command });
        string clientRequestId = "eve;" + Guid.NewGuid().ToString("D");
        using var response = await SendAsync(_managementEndpoint, payload, cancellationToken, clientRequestId);

        if (response.IsSuccessStatusCode)
            return;

        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        string hint = response.StatusCode == HttpStatusCode.Forbidden
            ? $" This is usually an identity holding `viewers` but not `ingestors`; reads succeed and only writes fail. Re-run that identity's Role Assignment Data Explorer row, which grants both."
            : string.Empty;

        // A 400 can come back as a bare "Request is invalid" with no reason, so the reason is looked for before the failure is thrown.
        string diagnosed = string.Empty;
        if (response.StatusCode == HttpStatusCode.BadRequest && _log is not null)
        {
            await DiagnoseAsync(command, payload, clientRequestId, cancellationToken).ConfigureAwait(false);
            diagnosed = " The checks run after the refusal are in Logs, each a Diagnose line under this request id.";
        }

        throw new InvalidOperationException(
            $"Data Explorer command failed: {(int)response.StatusCode} {response.ReasonPhrase}.{hint}{diagnosed} requestId={clientRequestId} csl={command} response={body}");
    }

    // A management command that reads, returning Data Explorer's v1 answer whole.
    public async Task<string> ShowAsync(string command, CancellationToken cancellationToken)
    {
        string payload = JsonSerializer.Serialize(new { db = _database, csl = command });
        using var response = await SendAsync(_managementEndpoint, payload, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Data Explorer command failed: {(int)response.StatusCode} {response.ReasonPhrase}. {body}");

        return body;
    }

    // Whether the database holds the table, asked before a read so a table the first import has not made yet reads as not loaded rather than a 400.
    public async Task<bool> TableExistsAsync(string table, CancellationToken cancellationToken)
        => KustoTable.Read(await ShowAsync($".show tables | where TableName == {KustoText.Quote(table)} | project TableName", cancellationToken)).Count > 0;

    private async Task DiagnoseAsync(string command, string payload, string clientRequestId, CancellationToken cancellationToken)
    {
        string subject = (KustoCommandDiagnosis.TableOf(command) is { } table ? "write to " + table : "command") + " " + clientRequestId;
        _log!.Warn($"Diagnose {subject}: refused with 400; the command is {command.Length} characters, {Encoding.UTF8.GetByteCount(payload)} bytes as sent, to database {_database}. Read-only checks follow.");

        // .show commands records a refused command a moment after the refusal.
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

        var checks = KustoCommandDiagnosis.Checks(command, clientRequestId, _database);
        for (int index = 0; index < checks.Count; index++)
        {
            var check = checks[index];
            string? result = null;
            string? failure = null;
            try
            {
                result = check.Kind == KustoCommandCheckKind.Query
                    ? await QueryAsync(check.Text, cancellationToken).ConfigureAwait(false)
                    : await ShowAsync(check.Text, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failure = exception.Message;
            }

            _log.Warn(KustoCommandDiagnosis.Line(index + 1, checks.Count, subject, check, result, failure));
        }

        // Each probe sends the write again ending "| take 0", so it stores nothing whether accepted or refused.
        var probes = KustoCommandDiagnosis.ZeroRowProbes(command);
        var results = new List<(KustoCommandProbe Probe, bool Accepted)>();
        for (int index = 0; index < probes.Count; index++)
        {
            var probe = probes[index];
            string probePayload = JsonSerializer.Serialize(new { db = _database, csl = probe.Command });
            bool accepted;
            string said;
            try
            {
                using var response = await SendAsync(_managementEndpoint, probePayload, cancellationToken).ConfigureAwait(false);
                accepted = response.IsSuccessStatusCode;
                said = accepted ? "accepted" : $"refused {(int)response.StatusCode}: " + KustoCommandDiagnosis.Cut(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                accepted = false;
                said = "could not be sent: " + exception.Message;
            }

            results.Add((probe, accepted));
            _log.Warn($"Diagnose {subject} probe {index + 1}/{probes.Count}: {probe.Name}, storing no row. {said}");
        }

        _log.Warn($"Diagnose {subject} probes: {KustoCommandDiagnosis.ProbeSummary(results)}");
    }

    private async Task<HttpResponseMessage> SendAsync(Uri endpoint, string payload, CancellationToken cancellationToken, string? clientRequestId = null)
        => await KustoRetry.SendAsync(
            async token =>
            {
                var accessToken = await _credential.GetTokenAsync(new TokenRequestContext([DataExplorerScopes.Kusto]), token);
                var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                    Version = HttpVersion.Version11,
                    VersionPolicy = HttpVersionPolicy.RequestVersionExact
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Token);
                if (clientRequestId is not null)
                    request.Headers.TryAddWithoutValidation("x-ms-client-request-id", clientRequestId);
                return await HttpClient.SendAsync(request, token);
            },
            KustoRetryPolicy.Runtime,
            cancellationToken: cancellationToken);
}
