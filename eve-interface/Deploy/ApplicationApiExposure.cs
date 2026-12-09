using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// What the application registration must expose for the function app to accept a caller; it holds no secret.
// Graph's application object replaces api and appRoles whole, so a patch carries what is already there.
public static class ApplicationApiExposure
{
    public const int AccessTokenVersion = 2;

    // The public client the desktop signs a person in with (the Azure CLI's), pre-authorized so a person needs no consent prompt to call the functions.
    public const string DesktopSignInClientId = "04b07795-8ddb-461a-bbee-02f9e1bf7b46";

    // Claude's custom connector signs a person in with this registration as its client and comes back to these, so Eve MCP's token names the person.
    public static IReadOnlyList<string> ClaudeConnectorRedirectUris { get; } =
        ["https://claude.ai/api/mcp/auth_callback", "https://claude.com/api/mcp/auth_callback"];

    public static string IdentifierUri(string clientId) => $"api://{clientId}";

    // Fixed per registration, so a re-run writes the same ids and never a second scope or role.
    public static string ScopeId(string clientId) => DeployArm.DeterministicGuid($"{clientId}|scope|{maas.Providers.FunctionAppRoutes.UserScopeName}");

    public static string InvokeRoleId(string clientId) => DeployArm.DeterministicGuid($"{clientId}|role|{maas.Providers.FunctionAppRoutes.InvokeRole}");

    // Every way the registration falls short, one sentence each; the token version is a manifest setting and reported with the others.
    // Claude sends Eve MCP's address as the resource beside the scope, and Entra refuses the pair unless the address is also one of this registration's identifier URIs (AADSTS9010010).
    public static IReadOnlyList<string> Faults(JsonElement application, string clientId, string? mcpResourceUri = null, string? gatewayCallbackUri = null)
    {
        var faults = new List<string>();

        if (!IdentifierUris(application).Contains(IdentifierUri(clientId), StringComparer.OrdinalIgnoreCase))
            faults.Add($"it does not expose {IdentifierUri(clientId)}, so a token asked for that audience cannot be issued and every function app call is refused");

        if (mcpResourceUri is not null && !IdentifierUris(application).Contains(mcpResourceUri, StringComparer.OrdinalIgnoreCase))
            faults.Add($"it does not expose {mcpResourceUri}, so Entra refuses Claude's sign-in to Eve MCP as a resource that does not match its scope");

        if (!HasValue(Api(application)?["oauth2PermissionScopes"], maas.Providers.FunctionAppRoutes.UserScopeName))
            faults.Add($"it defines no {maas.Providers.FunctionAppRoutes.UserScopeName} scope, so the desktop cannot call the functions as you");

        if (!HasValue(Node(application, "appRoles"), maas.Providers.FunctionAppRoutes.InvokeRole))
            faults.Add($"it defines no {maas.Providers.FunctionAppRoutes.InvokeRole} app role, so nobody can be assigned the right to call the functions");

        if (!PreAuthorizes(Api(application), ScopeIdIn(Api(application)) ?? ScopeId(clientId)))
            faults.Add($"the desktop's sign-in client {DesktopSignInClientId} is not pre-authorized for the scope, so calling as you asks for a consent your tenant may refuse");

        string[] missingRedirects = MissingConnectorRedirects(application, gatewayCallbackUri);
        if (missingRedirects.Length > 0)
            faults.Add($"it does not accept {string.Join(" or ", missingRedirects)} as a public client redirect, so Claude's connector cannot sign anyone in to Eve MCP");

        return faults;
    }

    public static string Evidence(JsonElement application)
    {
        string[] uris = IdentifierUris(application);
        var api = Api(application);

        string scopes = string.Join(", ", Values(api?["oauth2PermissionScopes"]));
        string roles = string.Join(", ", Values(Node(application, "appRoles")));
        string preAuthorized = PreAuthorizes(api, ScopeIdIn(api) ?? string.Empty) ? DesktopSignInClientId : "none";

        return string.Join("; ",
            uris.Length == 0 ? "identifierUris: none" : $"identifierUris: {string.Join(", ", uris)}",
            $"scopes: {(scopes.Length > 0 ? scopes : "none")}",
            $"appRoles: {(roles.Length > 0 ? roles : "none")}",
            $"pre-authorized: {preAuthorized}",
            $"public client redirects: {(PublicClientRedirectUris(application).Length > 0 ? string.Join(", ", PublicClientRedirectUris(application)) : "none")}");
    }

    // The next PATCH that brings the registration closer, or null when it already exposes everything; other values on api and appRoles are kept.
    // Two passes, because Graph refuses to pre-authorize a scope the same request is creating.
    public static JsonObject? Patch(JsonElement application, string clientId, string? mcpResourceUri = null, string? gatewayCallbackUri = null)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("The client id is required to name the application ID URI.", nameof(clientId));

        var patch = new JsonObject();

        string[] uris = IdentifierUris(application);

        string[] wanted = mcpResourceUri is null ? [IdentifierUri(clientId)] : [IdentifierUri(clientId), mcpResourceUri];
        string[] missingUris = wanted.Except(uris, StringComparer.OrdinalIgnoreCase).ToArray();

        if (missingUris.Length > 0)
            patch["identifierUris"] = new JsonArray(uris.Concat(missingUris).Select(uri => (JsonNode?)JsonValue.Create(uri)).ToArray());

        var api = Api(application) ?? new JsonObject();
        bool apiChanged = false;

        bool versionMatches = api["requestedAccessTokenVersion"] is JsonValue value
            && value.TryGetValue(out int version)
            && version == AccessTokenVersion;

        if (!versionMatches)
        {
            api["requestedAccessTokenVersion"] = AccessTokenVersion;
            apiChanged = true;
        }

        string? scopeId = ScopeIdIn(api);

        if (scopeId is null)
        {
            ArrayAt(api, "oauth2PermissionScopes").Add(UserScope(clientId));
            apiChanged = true;
        }
        else if (!PreAuthorizes(api, scopeId))
        {
            ArrayAt(api, "preAuthorizedApplications").Add(new JsonObject
            {
                ["appId"] = DesktopSignInClientId,
                ["delegatedPermissionIds"] = new JsonArray(scopeId)
            });
            apiChanged = true;
        }

        if (apiChanged)
            patch["api"] = api;

        var roles = Node(application, "appRoles") as JsonArray ?? new JsonArray();

        if (!HasValue(roles, maas.Providers.FunctionAppRoutes.InvokeRole))
        {
            roles.Add(new JsonObject
            {
                ["id"] = InvokeRoleId(clientId),
                ["value"] = maas.Providers.FunctionAppRoutes.InvokeRole,
                ["displayName"] = "Invoke Eve's functions",
                ["description"] = "Call fnGenerate, fnEnrich, Learn and Transcribe in the function app.",
                ["allowedMemberTypes"] = new JsonArray("User", "Application"),
                ["isEnabled"] = true
            });
            patch["appRoles"] = roles;
        }

        string[] missingRedirects = MissingConnectorRedirects(application, gatewayCallbackUri);
        if (missingRedirects.Length > 0)
            patch["publicClient"] = new JsonObject
            {
                ["redirectUris"] = new JsonArray(PublicClientRedirectUris(application).Concat(missingRedirects).Select(uri => (JsonNode?)JsonValue.Create(uri)).ToArray())
            };

        return patch.Count == 0 ? null : patch;
    }

    // Claude's own callbacks, and the gateway's when it signs Claude in itself (EveOAuth), since Entra then redirects to the gateway.
    private static string[] MissingConnectorRedirects(JsonElement application, string? gatewayCallbackUri)
        => ClaudeConnectorRedirectUris.Concat(gatewayCallbackUri is null ? [] : [gatewayCallbackUri])
            .Except(PublicClientRedirectUris(application), StringComparer.OrdinalIgnoreCase).ToArray();

    private static string[] PublicClientRedirectUris(JsonElement application)
        => application.TryGetProperty("publicClient", out var publicClient) && publicClient.ValueKind == JsonValueKind.Object
            && publicClient.TryGetProperty("redirectUris", out var uris) && uris.ValueKind == JsonValueKind.Array
            ? uris.EnumerateArray().Where(uri => uri.ValueKind == JsonValueKind.String).Select(uri => uri.GetString()!).ToArray()
            : [];

    // The array under name, created in place when absent or null, so an existing one is added to rather than reattached.
    private static JsonArray ArrayAt(JsonObject parent, string name)
    {
        if (parent[name] is JsonArray existing)
            return existing;

        var created = new JsonArray();
        parent[name] = created;
        return created;
    }

    private static JsonObject UserScope(string clientId) => new()
    {
        ["id"] = ScopeId(clientId),
        ["value"] = maas.Providers.FunctionAppRoutes.UserScopeName,
        ["type"] = "User",
        ["isEnabled"] = true,
        ["adminConsentDisplayName"] = "Call Eve's functions as you",
        ["adminConsentDescription"] = "Lets the desktop call fnGenerate, fnEnrich, Learn and Transcribe on behalf of the signed-in person.",
        ["userConsentDisplayName"] = "Call Eve's functions as you",
        ["userConsentDescription"] = "Lets the desktop call Eve's functions on your behalf."
    };

    private static JsonObject? Api(JsonElement application)
        => Node(application, "api") as JsonObject;

    // A mutable copy, so a patch can add to what is there without dropping it; origin is stripped because Graph reads it and refuses it in a PATCH.
    private static JsonNode? Node(JsonElement application, string name)
    {
        if (application.ValueKind != JsonValueKind.Object || !application.TryGetProperty(name, out var found) || found.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return null;

        var copy = JsonNode.Parse(found.GetRawText());
        StripOrigin(copy);
        return copy;
    }

    private static void StripOrigin(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject item:
                item.Remove("origin");
                foreach (var child in item.Select(pair => pair.Value).ToArray())
                    StripOrigin(child);
                break;
            case JsonArray items:
                foreach (var child in items)
                    StripOrigin(child);
                break;
        }
    }

    private static string? ScopeIdIn(JsonObject? api)
        => (api?["oauth2PermissionScopes"] as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault(scope => (string?)scope["value"] == maas.Providers.FunctionAppRoutes.UserScopeName)?["id"]?.GetValue<string>();

    private static bool PreAuthorizes(JsonObject? api, string scopeId)
        => (api?["preAuthorizedApplications"] as JsonArray)?
            .OfType<JsonObject>()
            .Any(entry => string.Equals((string?)entry["appId"], DesktopSignInClientId, StringComparison.OrdinalIgnoreCase)
                && (entry["delegatedPermissionIds"] as JsonArray)?.Any(id => string.Equals((string?)id, scopeId, StringComparison.OrdinalIgnoreCase)) == true) == true;

    private static bool HasValue(JsonNode? array, string value)
        => Values(array).Contains(value, StringComparer.Ordinal);

    private static IEnumerable<string> Values(JsonNode? array)
        => (array as JsonArray)?.OfType<JsonObject>().Select(item => (string?)item["value"]).Where(item => item is not null).Select(item => item!) ?? [];

    private static string[] IdentifierUris(JsonElement application)
        => application.TryGetProperty("identifierUris", out var uris) && uris.ValueKind == JsonValueKind.Array
            ? uris.EnumerateArray()
                .Where(uri => uri.ValueKind == JsonValueKind.String)
                .Select(uri => uri.GetString()!)
                .ToArray()
            : [];
}
