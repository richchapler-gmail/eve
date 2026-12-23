using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;

namespace maas.Functions;

// The one Prepare both channels call: the cluster first, as this app's identity, then the warming steps once it is running.
// Each call is short and idempotent; waiting out a start is the caller polling, because a start outlasts an HTTP call.
// eve-documentation/DECISIONS.md#decision-prepare-is-one-function-with-blocking-and-warming-steps
public sealed class PrepareEntryPoints
{
    public const string ArmBaseUri = "https://management.azure.com";
    public const string ArmScope = "https://management.azure.com/.default";
    public const string ClusterApiVersion = "2023-08-15";

    public const string ReadModelKey = "read the model key";
    public const string SignInToDataExplorer = "sign in to Azure Data Explorer";
    public const string RunTinyQuery = "run a tiny query";
    public const string SignInToEventHub = "sign in to the Event Hub";

    // ARM answers a read or a start request in seconds; this is room for a cold token, not for the start itself.
    public static readonly TimeSpan ArmTimeout = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan TinyQueryTimeout = TimeSpan.FromSeconds(30);

    private readonly string _clusterName;
    private readonly Func<CancellationToken, Task<string>> _readClusterState;
    private readonly Func<CancellationToken, Task> _requestStart;
    private readonly IReadOnlyList<(string Name, Func<CancellationToken, Task> Work)> _warming;
    private readonly Action<string> _started;

    // started is told once for each start asked of a stopped cluster, so Logs say when a nightly stop ended and who ended it.
    public PrepareEntryPoints(
        string clusterName,
        Func<CancellationToken, Task<string>> readClusterState,
        Func<CancellationToken, Task> requestStart,
        IReadOnlyList<(string Name, Func<CancellationToken, Task> Work)> warming,
        Action<string>? started = null)
    {
        _started = started ?? (static _ => { });
        _clusterName = string.IsNullOrWhiteSpace(clusterName) ? "Azure Data Explorer" : clusterName;
        _readClusterState = readClusterState ?? throw new ArgumentNullException(nameof(readClusterState));
        _requestStart = requestStart ?? throw new ArgumentNullException(nameof(requestStart));
        _warming = warming ?? throw new ArgumentNullException(nameof(warming));
    }

    // The cluster first, then the warming steps, all through the singletons the turns use.
    public static PrepareEntryPoints Create(
        FunctionSettings settings,
        TokenCredential credential,
        HttpClient http,
        AnthropicKeyCache keys,
        NonRetryingKustoClient kusto,
        Func<CancellationToken, Task> connectEventHub,
        Action<string>? started = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string ClusterId() => FunctionSettings.Required(settings.DataExplorerClusterId, FunctionSettings.DataExplorerClusterIdSetting);

        return new PrepareEntryPoints(
            ClusterNameOf(settings.DataExplorerClusterId),
            token => ReadClusterStateAsync(http, credential, ClusterId(), token),
            token => RequestStartAsync(http, credential, ClusterId(), token),
            new List<(string Name, Func<CancellationToken, Task> Work)>
            {
                (ReadModelKey, async token => await keys.GetAsync(forceReread: false, token).ConfigureAwait(false)),
                (SignInToDataExplorer, async token => await kusto.GetTokenAsync(token).ConfigureAwait(false)),
                (RunTinyQuery, async token =>
                {
                    var reply = await kusto.QueryV2Async("print Ready = 1", TinyQueryTimeout, token).ConfigureAwait(false);
                    if (!reply.IsSuccess)
                        throw new InvalidOperationException($"Azure Data Explorer answered {reply.Status}.");
                }),
                (SignInToEventHub, connectEventHub),
            },
            started);
    }

    public static string StartedLine(string clusterName) => $"Data Explorer {clusterName} was found Stopped; prepare_conversation asked Azure to start it";

    public async Task<JsonObject> PrepareConversationAsync(CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();
        var steps = new List<PrepareStepReport>();
        var clock = Stopwatch.StartNew();
        string clusterState = "unknown";
        string state;
        string detail;
        string evidence = string.Empty;

        try
        {
            clusterState = await _readClusterState(cancellationToken).ConfigureAwait(false);
            (bool requestStart, state, detail) = PrepareClusterDecision.For(_clusterName, clusterState);

            if (requestStart)
            {
                try
                {
                    await _requestStart(cancellationToken).ConfigureAwait(false);
                    _started(StartedLine(_clusterName));
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    state = PrepareStepReport.Failed;
                    detail = $"{_clusterName} is Stopped and could not be started: {FailureChain.Describe(exception)}. Start it from the Azure portal";
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            state = PrepareStepReport.Failed;
            detail = PrepareClusterDecision.ReadFailed(_clusterName, ArmStatusOf(exception));
            evidence = $"{_clusterName} could not be read: {FailureChain.Describe(exception)}";
        }

        steps.Add(new PrepareStepReport(PrepareClusterDecision.StepName, PrepareStepReport.Blocking, state, clock.ElapsedMilliseconds, detail, evidence));

        // Warming waits for the cluster, since every one of these steps reaches into it or into what a turn on it calls.
        if (state == PrepareStepReport.Ready)
        {
            foreach (var (name, work) in _warming)
            {
                clock.Restart();
                try
                {
                    await work(cancellationToken).ConfigureAwait(false);
                    steps.Add(new PrepareStepReport(name, PrepareStepReport.Warming, PrepareStepReport.Ready, clock.ElapsedMilliseconds, string.Empty));
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    steps.Add(new PrepareStepReport(name, PrepareStepReport.Warming, PrepareStepReport.Failed, clock.ElapsedMilliseconds, FailureChain.Describe(exception)));
                }
            }
        }

        return new PrepareReport(clusterState, steps, total.ElapsedMilliseconds).ToJson();
    }

    // The HTTP status ARM refused with, or null when no answer came back, such as a token that could not be had.
    public static int? ArmStatusOf(Exception exception)
        => exception is HttpRequestException { StatusCode: { } status } ? (int)status : null;

    public static string ClusterNameOf(string? clusterId)
    {
        string trimmed = (clusterId ?? string.Empty).TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        return slash < 0 ? trimmed : trimmed[(slash + 1)..];
    }

    public static string ReadClusterState(string body)
        => JsonNode.Parse(body)?["properties"]?["state"] is JsonValue value && value.TryGetValue(out string? state) && !string.IsNullOrWhiteSpace(state)
            ? state
            : "unknown";

    private static async Task<string> ReadClusterStateAsync(HttpClient http, TokenCredential credential, string clusterId, CancellationToken cancellationToken)
    {
        string body = await SendArmAsync(http, credential, HttpMethod.Get, $"{ArmBaseUri}{clusterId}?api-version={ClusterApiVersion}", cancellationToken)
            .ConfigureAwait(false);
        return ReadClusterState(body);
    }

    private static Task RequestStartAsync(HttpClient http, TokenCredential credential, string clusterId, CancellationToken cancellationToken)
        => SendArmAsync(http, credential, HttpMethod.Post, $"{ArmBaseUri}{clusterId}/start?api-version={ClusterApiVersion}", cancellationToken);

    private static async Task<string> SendArmAsync(HttpClient http, TokenCredential credential, HttpMethod method, string uri, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ArmTimeout);

        var token = await credential.GetTokenAsync(new TokenRequestContext([ArmScope]), timeout.Token).ConfigureAwait(false);

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

        using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"ARM answered {(int)response.StatusCode} {response.ReasonPhrase} to {method} {uri}: {JsonKinds.Truncate(body, 300)}", null, response.StatusCode);

        return body;
    }
}
