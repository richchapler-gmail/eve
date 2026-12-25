using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// The App Service authentication the function app runs behind, as the authsettingsV2 body the Call Handler step writes and the read-back it compares.
// A request without a token is answered 401 by the platform; the functions then check the token's role in code.
// decision-the-function-app-requires-a-token
public static class FunctionAppAuthentication
{
    public const string ApiVersion = "2023-12-01";

    // The Functions host's own admin endpoints, which Easy Auth must not stand in front of.
    public const string AdminPath = "/admin/*";

    // How the manifest names these settings on azure-call-handler, so the site's own checks can leave them to this class.
    public const string ManifestPathPrefix = "authsettingsV2.";

    public static string Issuer(string tenantId) => $"https://login.microsoftonline.com/{tenantId}/v2.0";

    // Both spellings, because a v2 token carries the client id as its audience and a v1 token the application ID URI.
    public static IReadOnlyList<string> Audiences(string clientId) => [clientId, $"api://{clientId}"];

    public static bool OwnsManifestPath(string path)
        => path.StartsWith(ManifestPathPrefix, StringComparison.Ordinal);

    public static JsonObject Body(string tenantId, string clientId)
    {
        RequireIds(tenantId, clientId);

        return new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["platform"] = new JsonObject { ["enabled"] = true },
                ["globalValidation"] = new JsonObject
                {
                    ["requireAuthentication"] = true,
                    ["unauthenticatedClientAction"] = "Return401",
                    ["excludedPaths"] = new JsonArray(AdminPath)
                },
                ["identityProviders"] = new JsonObject
                {
                    ["azureActiveDirectory"] = new JsonObject
                    {
                        ["enabled"] = true,
                        ["registration"] = new JsonObject
                        {
                            ["clientId"] = clientId,
                            ["openIdIssuer"] = Issuer(tenantId)
                        },
                        ["validation"] = new JsonObject
                        {
                            ["allowedAudiences"] = new JsonArray(Audiences(clientId).Select(audience => (JsonNode?)JsonValue.Create(audience)).ToArray()),
                            // Written explicitly and without allowedApplications, because Azure treats an absent policy as "specific client applications, none listed" and answers every token 403.
                            // platform-easy-auth-refuses-every-client-unless-the-policy-is-written
                            ["defaultAuthorizationPolicy"] = new JsonObject { ["allowedPrincipals"] = new JsonObject() },
                            ["jwtClaimChecks"] = new JsonObject()
                        }
                    }
                },
                ["login"] = new JsonObject
                {
                    ["tokenStore"] = new JsonObject { ["enabled"] = false }
                }
            }
        };
    }

    // The manifest's authsettingsV2 paths read off the GET response, absent ones as null; tokenStore reads false when omitted, which is its documented default.
    public static Dictionary<string, string?> Observe(IEnumerable<string> manifestPaths, JsonElement? observed)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        JsonElement? properties = Properties(observed);

        foreach (string path in manifestPaths.Where(OwnsManifestPath))
        {
            string inner = path[ManifestPathPrefix.Length..];

            values[path] = properties is { } found
                ? PermanentResourceCheck.ReadPath(found, inner, inner == "login.tokenStore.enabled" ? "false" : null)
                : null;
        }

        return values;
    }

    // Every way the read-back differs from Body, one sentence each; empty when Easy Auth validates tokens for this registration exactly as written.
    public static IReadOnlyList<string> Differences(JsonElement? observed, string tenantId, string clientId)
    {
        RequireIds(tenantId, clientId);

        if (Properties(observed) is not { } properties)
            return ["no authsettingsV2 configuration was read back, so App Service authentication is not known to be on"];

        var differences = new List<string>();

        void Expect(string path, string expected, string? whenAbsent = null)
        {
            string? value = PermanentResourceCheck.ReadPath(properties, path, whenAbsent);

            if (!string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase))
                differences.Add($"{path} is {value ?? "unset"}, expected {expected}");
        }

        void ExpectSet(string path, IReadOnlyCollection<string> expected)
        {
            string[] values = ReadStrings(properties, path);
            bool same = values.Length == expected.Count
                && expected.All(item => values.Contains(item, StringComparer.OrdinalIgnoreCase));

            if (!same)
                differences.Add($"{path} is [{string.Join(", ", values)}], expected [{string.Join(", ", expected)}]");
        }

        Expect("platform.enabled", "true");
        Expect("globalValidation.requireAuthentication", "true");
        Expect("globalValidation.unauthenticatedClientAction", "Return401");
        ExpectSet("globalValidation.excludedPaths", [AdminPath]);
        Expect("identityProviders.azureActiveDirectory.enabled", "true");
        Expect("identityProviders.azureActiveDirectory.registration.clientId", clientId);

        string? issuer = PermanentResourceCheck.ReadPath(properties, "identityProviders.azureActiveDirectory.registration.openIdIssuer");

        if (!string.Equals(issuer?.Trim().TrimEnd('/'), Issuer(tenantId), StringComparison.OrdinalIgnoreCase))
            differences.Add($"identityProviders.azureActiveDirectory.registration.openIdIssuer is {issuer ?? "unset"}, expected {Issuer(tenantId)}");

        ExpectSet("identityProviders.azureActiveDirectory.validation.allowedAudiences", Audiences(clientId).ToArray());
        Expect("login.tokenStore.enabled", "false", whenAbsent: "false");

        const string policyPath = "identityProviders.azureActiveDirectory.validation.defaultAuthorizationPolicy";

        if (!TryRead(properties, policyPath, out var policy) || policy.ValueKind != JsonValueKind.Object)
            differences.Add($"{policyPath} is unset, which Azure treats as no client application allowed, so every token is refused with 403");
        else if (policy.TryGetProperty("allowedApplications", out var allowed) && allowed.ValueKind == JsonValueKind.Array)
            differences.Add($"{policyPath}.allowedApplications is [{string.Join(", ", allowed.EnumerateArray().Select(item => item.ToString()))}], expected unset, because the Functions.Invoke role decides who may call and the desktop signs in through another client");

        return differences;
    }

    private static JsonElement? Properties(JsonElement? observed)
    {
        if (observed is not { ValueKind: JsonValueKind.Object } root)
            return null;

        return root.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? properties
            : null;
    }

    private static bool TryRead(JsonElement root, string path, out JsonElement found)
    {
        found = root;

        foreach (string segment in path.Split('.'))
        {
            if (found.ValueKind != JsonValueKind.Object || !found.TryGetProperty(segment, out found))
                return false;
        }

        return true;
    }

    private static string[] ReadStrings(JsonElement root, string path)
    {
        JsonElement current = root;

        foreach (string segment in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                return [];
        }

        return current.ValueKind == JsonValueKind.Array
            ? current.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!.Trim())
                .ToArray()
            : [];
    }

    private static void RequireIds(string tenantId, string clientId)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new ArgumentException("A tenant id is required to name the token issuer.", nameof(tenantId));

        if (string.IsNullOrWhiteSpace(clientId))
            throw new ArgumentException("The application registration's client id is required to name the token audience.", nameof(clientId));
    }
}

// The app settings the Call Handler step writes for the model functions, spelled as eve-functions' FunctionSettings reads them.
public static class FunctionAppSettingNames
{
    public const string KustoQueryUri = "MAAS_KUSTO_QUERY_URI";
    public const string KustoDatabase = "MAAS_KUSTO_DATABASE";
    public const string KeyVaultUri = "MAAS_KEY_VAULT_URI";
    public const string AnthropicSecretName = "MAAS_ANTHROPIC_SECRET_NAME";
    public const string CallerRole = "MAAS_CALLER_ROLE";
    public const string DataExplorerClusterId = "MAAS_DATA_EXPLORER_CLUSTER_ID";
    public const string BaselineModel = "MAAS_BASELINE_MODEL";
    public const string RestateModel = "MAAS_RESTATE_MODEL";
    public const string SummarizeModel = "MAAS_SUMMARIZE_MODEL";
    public const string FoundryEmbeddingsUri = "MAAS_FOUNDRY_EMBEDDINGS_URI";
    public const string TestResourceGroup = "MAAS_TEST_RESOURCE_GROUP";
    public const string DefaultDomain = "MAAS_DEFAULT_DOMAIN";
    public const string EveUsersGroupId = "MAAS_EVE_USERS_GROUP_ID";
    public const string EmailEndpoint = "MAAS_EMAIL_ENDPOINT";
    public const string EmailSender = "MAAS_EMAIL_SENDER";
    public const string EmailRecipient = "MAAS_EMAIL_RECIPIENT";
}

// The rule that keeps the caller role behind Easy Auth: the role is read from a claims header only Easy Auth vouches for.
// decision-the-caller-role-is-written-only-behind-easy-auth
public static class FunctionAppCallers
{
    // The caller role is withheld unless the read-back proved Easy Auth on; every other setting is unaffected.
    public static bool MayWrite(string settingName, bool authenticationValidated)
        => authenticationValidated
           || !string.Equals(settingName, FunctionAppSettingNames.CallerRole, StringComparison.OrdinalIgnoreCase);
}
