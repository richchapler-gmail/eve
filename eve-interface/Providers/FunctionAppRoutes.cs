using System;
using System.Linq;
using System.Net.Http;

namespace eve.Providers;

// Where fnGenerate, enrich_prompt, Transcribe and Prepare answer in the function app, and the token audience every caller asks for.
// The item segment keeps each item's routes apart in one app; Prepare is its own item, called by both channels.
public static class FunctionAppRoutes
{
    // A function is routed by its own name, functions/send_event/invoke, the same name its MCP tool carries; CLAUDE.md, "Every function is
    // named in the MCP way".
    public const string FunctionsItem = "functions";
    public const string PrepareItem = "prepare";

    public const string RunTurnFunction = "run_turn";
    public const string StartEvaluationFunction = "start_evaluation";

    // The evaluation flow's functions: named evaluate-<verb>-<object>, routed evaluate/functions/<verb>-<object>/invoke.
    public const string EvaluateItem = "evaluate";
    public const string StartTrialFunction = "start-trial";
    public const string RunStepFunction = "run-step";

    // Functions any flow calls: named shared-<verb>-<object>, routed shared/functions/<verb>-<object>/invoke.
    public const string SharedItem = "shared";
    public const string PurgeTranscriptsFunction = "purge-transcripts";
    public const string PurgeGraphFunction = "purge-graph";
    public const string PurgeLogsFunction = "purge-logs";
    public const string PurgeCostsFunction = "purge-costs";

    // The default host App Service gives a site, used when no deployment recorded the host it reported.
    public static string HostFor(string functionAppName)
    {
        if (string.IsNullOrWhiteSpace(functionAppName))
            throw new ArgumentException("A function app name is required to compose its host.", nameof(functionAppName));

        return $"{functionAppName.Trim().ToLowerInvariant()}.azurewebsites.net";
    }

    // The recorded host wins over the composed one, because the site reports its own; null when neither is known.
    public static string? ResolveHost(string? recordedHost, string? functionAppName)
    {
        string? host = BareHost(recordedHost);

        if (host is not null)
            return host;

        return string.IsNullOrWhiteSpace(functionAppName) ? null : HostFor(functionAppName);
    }

    public static string FunctionUri(string host, string function)
    {
        string bare = BareHost(host)
            ?? throw new ArgumentException("A function app host is required; a route without one addresses nothing.", nameof(host));

        if (string.IsNullOrWhiteSpace(function))
            throw new ArgumentException("A function name is required.", nameof(function));

        return $"https://{bare}/api/{FunctionsItem}/{function}/invoke";
    }

    public static string InvokeUri(string host, string item, string function)
    {
        string bare = BareHost(host)
            ?? throw new ArgumentException("A function app host is required; a route without one addresses nothing.", nameof(host));

        if (string.IsNullOrWhiteSpace(item))
            throw new ArgumentException("An item segment is required.", nameof(item));

        if (string.IsNullOrWhiteSpace(function))
            throw new ArgumentException("A function name is required.", nameof(function));

        return $"https://{bare}/api/{item}/functions/{function}/invoke";
    }

    // Each request names what it came from, so the function app's log lines name it too: eve-documentation/DECISIONS.md#decision-every-record-names-its-source-as-it-identifies-itself.
    public const string SourceHeader = "Eve-Source";

    public static void NameSource(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Headers.TryAddWithoutValidation(SourceHeader, eve.Diagnostics.AppLog.CurrentSource);
    }

    // Every call the desktop makes to the function app: a JSON POST with the caller's token and its source named, built once for all of them.
    public static HttpRequestMessage InvokeRequest(string uri, string json, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        NameSource(request);
        return request;
    }

    // The app role a caller must hold, as a person or as a managed identity; the function app refuses a token without it.
    public const string InvokeRole = "Functions.Invoke";

    // The delegated permission a person's token carries when the desktop calls on their behalf.
    public const string UserScopeName = "user_impersonation";

    // What a managed identity asks for: the app's own audience, with its app roles in the token.
    public static string Scope(string clientId)
        => $"{ApplicationIdUri(clientId)}/.default";

    // What a person's sign-in asks for, so the token carries both who they are and the roles assigned to them.
    public static string UserScope(string clientId)
        => $"{ApplicationIdUri(clientId)}/{UserScopeName}";

    private static string ApplicationIdUri(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException(
                "The application registration's client id is required to ask for a function app token. Deploy the Azure Application Registration step.",
                nameof(clientId));

        return $"api://{clientId.Trim()}";
    }

    // What a refusal said: its body, or, when the platform refused with none, the WWW-Authenticate header that names why.
    // An Easy Auth or platform 403 has an empty body, and "(empty)" in a log tells nobody what to fix.
    public static string FailureText(HttpResponseMessage response, string body, string? token = null)
    {
        if (!string.IsNullOrWhiteSpace(body))
            return body;

        string challenge = string.Join(", ", response.Headers.WwwAuthenticate.Select(header => header.ToString()));
        string said = challenge.Length > 0 ? $"WWW-Authenticate: {challenge}" : string.Empty;

        return token is null ? said : $"{said} [{TokenSummary(token)}]".TrimStart();
    }

    // What the refused token claimed, never the token itself, so a platform refusal with no body still shows which audience, issuer, client and roles it was judged on.
    public static string TokenSummary(string? token)
    {
        string[] parts = (token ?? string.Empty).Split('.');
        if (parts.Length < 2)
            return "token: not a JWT";

        try
        {
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');

            using var claims = System.Text.Json.JsonDocument.Parse(Convert.FromBase64String(payload));
            var root = claims.RootElement;

            string Claim(string name) => root.TryGetProperty(name, out var value)
                ? value.ValueKind == System.Text.Json.JsonValueKind.Array
                    ? string.Join(" ", value.EnumerateArray().Select(item => item.ToString()))
                    : value.ToString()
                : "none";

            string age = root.TryGetProperty("iat", out var issued) && issued.TryGetInt64(out long issuedAt)
                ? $"{(DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(issuedAt)).TotalMinutes:0} min"
                : "unknown";

            return $"token: aud={Claim("aud")}, iss={Claim("iss")}, ver={Claim("ver")}, azp={Claim("azp")}, scp={Claim("scp")}, roles={Claim("roles")}, issued {age} ago";
        }
        catch (Exception exception) when (exception is FormatException or System.Text.Json.JsonException)
        {
            return "token: unreadable";
        }
    }

    // A host as a person might paste it, with or without the scheme and a trailing slash.
    private static string? BareHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string host = value.Trim();

        if (host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            host = host["https://".Length..];
        else if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            host = host["http://".Length..];

        host = host.TrimEnd('/');

        return host.Length == 0 ? null : host;
    }
}
