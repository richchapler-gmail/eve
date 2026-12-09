using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using maas.Diagnostics;

namespace maas.Data;

// Read path for Analyze, shaped like DataExplorerCostStore because it is the same transport.
// It is read-only and costs nothing: no model is called, here or in Data Explorer.
public sealed class AnalyzeStore
{
    private static readonly HttpClient _httpClient = new();

    private readonly Uri _queryEndpoint;
    private readonly string _databaseName;
    private readonly TokenCredential _credential;

    public AnalyzeStore(string queryUri, string databaseName, TokenCredential credential)
    {
        var baseUri = new Uri(queryUri.TrimEnd('/') + "/");
        _queryEndpoint = new Uri(baseUri, "v2/rest/query");
        _databaseName = databaseName;
        _credential = CachingTokenCredential.Wrap(credential);
    }

    public string DatabaseName => _databaseName;

    // A failure here must not cost the turn its answer, so the caller gets Empty and the reason is thrown
    // only when it asked for one. ReadAsync is the forgiving form; QueryAsync is the loud one tests use.
    public async Task<PromptAnalysis> ReadAsync(
        string prompt,
        DateTimeOffset saidAt,
        string timeZone,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await QueryAsync(prompt, saidAt, timeZone, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return PromptAnalysis.Empty;
        }
    }

    // One query per row, run together, so each row can be run on its own: eve-documentation/DECISIONS.md#decision-every-dissect-row-is-its-own-query.
    // Live heuristic versions are read first, because a filtering row's query joins to its version's entries.
    public async Task<PromptAnalysis> QueryAsync(
        string prompt,
        DateTimeOffset saidAt,
        string timeZone,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return PromptAnalysis.Empty;

        var whole = Stopwatch.StartNew();

        var read = await Task.WhenAll(AnalyzeHeuristics.All
            .Select(async id => (Id: id, Read: await VersionAsync(id, cancellationToken).ConfigureAwait(false))))
            .ConfigureAwait(false);

        var versions = read
            .Where(pair => pair.Read.Version is not null)
            .ToDictionary(pair => pair.Id, pair => pair.Read.Version!, StringComparer.OrdinalIgnoreCase);

        var unreadById = read
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Read.Unread))
            .ToDictionary(pair => pair.Id, pair => pair.Read.Unread, StringComparer.OrdinalIgnoreCase);

        AnalyzeHeuristic? VersionOf(string question)
            => AnalyzeHeuristics.For(question) is { } id && versions.TryGetValue(id, out var version)
                ? version
                : null;

        var reads = AnalyzeMap.Entries
            .OrderBy(entry => entry.Ordinal)
            .Where(entry => AnalyzeHeuristics.For(entry.Question) is not { } id || versions.ContainsKey(id))
            .Select(entry => RowAsync(entry.Question, prompt, saidAt, timeZone, VersionOf(entry.Question), cancellationToken))
            .ToList();

        var answered = await Task.WhenAll(reads).ConfigureAwait(false);
        var findings = answered.SelectMany(found => found).ToList();

        // A row with no version has no query to try, so it is written as not run, with why the version could not be had.
        foreach (var pair in read.Where(pair => pair.Read.Version is null))
        {
            string question = AnalyzeHeuristics.QuestionFor(pair.Id) ?? pair.Id;

            findings.Add(AnalyzeFinding.Failed(
                question,
                string.IsNullOrWhiteSpace(pair.Read.Unread) ? "no version of the heuristic was read" : pair.Read.Unread,
                string.Empty,
                TimeSpan.Zero,
                AnalyzeMap.For(question)?.Ordinal ?? int.MaxValue,
                1));
        }

        whole.Stop();

        return new PromptAnalysis([.. findings], whole.Elapsed, versions, unreadById);
    }

    // The version, or why there is none, returned rather than logged because the merge line is where a reader
    // tells "no live row" from "could not find out".
    public async Task<(AnalyzeHeuristic? Version, string Unread)> VersionAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var rows = await ReadAsync(AnalyzeHeuristics.LatestQuery(id), cancellationToken)
                .ConfigureAwait(false);

            var version = AnalyzeHeuristics.Read(rows);

            return (version, version is null ? "the table holds no live version" : string.Empty);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, exception.Message);
        }
    }

    public Task<IReadOnlyList<AnalyzeFinding>> RowAsync(
        string question,
        string prompt,
        DateTimeOffset saidAt,
        string timeZone,
        CancellationToken cancellationToken = default)
        => RowAsync(question, prompt, saidAt, timeZone, null, cancellationToken);

    // Timed on its own; a row that could not run comes back as a row carrying its reason and the query tried:
    // eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
    public async Task<IReadOnlyList<AnalyzeFinding>> RowAsync(
        string question,
        string prompt,
        DateTimeOffset saidAt,
        string timeZone,
        AnalyzeHeuristic? version,
        CancellationToken cancellationToken = default)
    {
        int ordinal = AnalyzeMap.For(question)?.Ordinal ?? int.MaxValue;
        string csl;

        try
        {
            csl = AnalyzeRowQuery.Build(question, prompt, saidAt, timeZone, version);
        }
        catch (InvalidOperationException exception)
        {
            // No query could be written at all, which is a filtering row with no live heuristic
            // version. There is nothing to retry and nothing to paste, and the row still has to appear.
            return [AnalyzeFinding.Failed(question, exception.Message, string.Empty, TimeSpan.Zero, ordinal, 1)];
        }

        var timer = Stopwatch.StartNew();

        // One more try, only for the transport: KustoRetry already retries transient statuses, and a refusal
        // is a fact about the query that a second call would only repeat.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var rows = await ReadAsync(csl, cancellationToken).ConfigureAwait(false);
                timer.Stop();

                return Attempted(AnalyzeRowQuery.Read(question, rows, csl, timer.Elapsed), attempt);
            }
            catch (AnalyzeQueryException refused)
            {
                timer.Stop();
                return [AnalyzeFinding.Failed(question, refused.Message, csl, timer.Elapsed, ordinal, attempt)];
            }
            catch (Exception transport) when (transport is not OperationCanceledException)
            {
                if (attempt >= RowAttempts)
                {
                    timer.Stop();

                    // The whole chain: a lost handshake names its cause below the wrapper, and a row that
                    // reads "see inner exception" has told the reader nothing they can act on.
                    return [AnalyzeFinding.Failed(
                        question, FailureChain.Describe(transport), csl, timer.Elapsed, ordinal, attempt)];
                }
            }
        }
    }

    // Two: the one the row was asked for and the one the transport is given to make good on. More than
    // that belongs in KustoRetry, which is where the service's own transient statuses are already waited on.
    private const int RowAttempts = 2;

    // A second try is reported even when it worked, because it is evidence about the transport.
    private static IReadOnlyList<AnalyzeFinding> Attempted(IReadOnlyList<AnalyzeFinding> findings, int attempts)
        => attempts <= 1 ? findings : [.. findings.Select(finding => finding with { Attempts = attempts })];

    private async Task<IReadOnlyList<KustoRow>> ReadAsync(string csl, CancellationToken cancellationToken)
    {
        string requestJson = JsonSerializer.Serialize(new { db = _databaseName, csl });

        var token = await _credential.GetTokenAsync(
            new TokenRequestContext([DataExplorerScopes.Kusto]),
            cancellationToken).ConfigureAwait(false);

        using var response = await KustoRetry.SendAsync(
            innerToken => _httpClient.SendAsync(CreateRequest(requestJson, token.Token), innerToken),
            KustoRetryPolicy.Runtime,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        string responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new AnalyzeQueryException(
                $"Data Explorer answered {(int)response.StatusCode} {response.ReasonPhrase} for an Analyze row. db={_databaseName}; response={Truncate(responseText)}");

        return KustoTable.Read(responseText);
    }

    private HttpRequestMessage CreateRequest(string requestJson, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _queryEndpoint)
        {
            Content = new StringContent(requestJson, Encoding.UTF8, "application/json"),
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static string Truncate(string value)
        => string.IsNullOrEmpty(value) || value.Length <= 600 ? value : value[..600] + "...";
}

public sealed class AnalyzeQueryException(string message) : Exception(message);
