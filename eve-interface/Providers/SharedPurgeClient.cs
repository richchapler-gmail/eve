using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Diagnostics;

namespace maas.Providers;

// The desktop's call to the shared purge functions, signed in as the person; the commands themselves run in the function app.
// eve-documentation/DECISIONS.md#decision-purge-is-a-shared-function-per-kind-of-record
public sealed class SharedPurgeClient
{
    // Long enough for a purge that waits on the view; a purge that outlasts it reports its time-out as a failure.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;

    private readonly string _host;

    public SharedPurgeClient(string host, Func<CancellationToken, Task<string>> tokenProvider, HttpMessageHandler? handler = null)
    {
        _host = host;
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = DefaultTimeout;
    }

    public string UriFor(string function) => FunctionAppRoutes.InvokeUri(_host, FunctionAppRoutes.SharedItem, function);

    // The shared functions sit on the same function app as another route, so a channel that knows one needs no new setting.
    public static SharedPurgeClient Beside(string siblingInvokeUri, Func<CancellationToken, Task<string>> tokenProvider)
    {
        if (!Uri.TryCreate(siblingInvokeUri, UriKind.Absolute, out var sibling))
            throw new ArgumentException($"Not an absolute invoke route: {siblingInvokeUri}", nameof(siblingInvokeUri));
        return new SharedPurgeClient(sibling.Host, tokenProvider);
    }

    // The shared function that empties a kind of record; every kind the Governance page offers has one.
    public static string FunctionFor(maas.Purge.PurgeGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        if (group == maas.Purge.PurgeRecordedData.Transcripts) return FunctionAppRoutes.PurgeTranscriptsFunction;
        if (group == maas.Purge.PurgeRecordedData.Graph) return FunctionAppRoutes.PurgeGraphFunction;
        if (group == maas.Purge.PurgeRecordedData.Logs) return FunctionAppRoutes.PurgeLogsFunction;
        if (group == maas.Purge.PurgeRecordedData.Costs) return FunctionAppRoutes.PurgeCostsFunction;
        throw new ArgumentException($"No shared purge function empties {group.Label}.", nameof(group));
    }

    // What the function receives: everyone true for everyone's rows, userId for one user's, exceptUserId for everyone's but one user's, userIdStartsWith for
    // every user whose id begins with it.
    public static string BodyFor(maas.Purge.PurgeWhose whose)
    {
        ArgumentNullException.ThrowIfNull(whose);
        if (whose.IsEveryone)
            return new JsonObject { ["everyone"] = true }.ToJsonString();
        string field = whose.Except ? "exceptUserId" : whose.StartsWith ? "userIdStartsWith" : "userId";
        return new JsonObject { [field] = whose.UserId!.Trim() }.ToJsonString();
    }

    // One shared purge by its function, e.g. purge-logs, for whose rows were chosen.
    // Never throws but on cancellation: a call that did not run comes back as one failure saying why.
    public async Task<SharedPurgeResult> PurgeAsync(string function, maas.Purge.PurgeWhose whose, CancellationToken cancellationToken)
    {
        string name = $"{FunctionAppRoutes.SharedItem}-{function}";
        try
        {
            string token = await _tokenProvider(cancellationToken).ConfigureAwait(false);
            using var request = FunctionAppRoutes.InvokeRequest(UriFor(function), BodyFor(whose), token);

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return SharedPurgeResult.NotRun($"{name} answered {(int)response.StatusCode}: {FunctionAppRoutes.FailureText(response, body, token)}");
            return Read(body, name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return SharedPurgeResult.NotRun($"{name} could not be reached: {FailureChain.Describe(ex)}");
        }
    }

    // The invoke envelope around the function's output: what it sent and what failed; a failed envelope is one failure with its message.
    public static SharedPurgeResult Read(string body, string name)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject root)
                return SharedPurgeResult.NotRun($"{name} answered with something other than an invoke envelope.");
            string? status = root["status"]?.GetValue<string>();
            if (!string.Equals(status, "Succeeded", StringComparison.OrdinalIgnoreCase) || root["output"] is not JsonObject output)
                return SharedPurgeResult.NotRun($"{name} failed: " + (root["errors"]?[0]?["message"]?.GetValue<string>() ?? "no reason given"));

            var sent = (output["sent"] as JsonArray ?? []).Select(item => item?["description"]?.GetValue<string>() ?? string.Empty).Where(text => text.Length > 0).ToArray();
            var failures = (output["failures"] as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).Where(text => text.Length > 0).ToArray();
            return new SharedPurgeResult(sent, failures);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return SharedPurgeResult.NotRun($"{name}'s answer could not be read: " + ex.Message);
        }
    }
}

// What a shared purge did: what each command it sent empties, and each failure as a sentence; a call that never ran is one failure.
public sealed record SharedPurgeResult(IReadOnlyList<string> Sent, IReadOnlyList<string> Failures)
{
    public static SharedPurgeResult NotRun(string reason) => new([], [reason]);
}
