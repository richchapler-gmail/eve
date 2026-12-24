using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;
using maas.Data;
using maas.Providers;


namespace maas.Deploy;

// Read-only discovery of permanent resources, which outranks what an old deployment state file recorded.
// It creates nothing; absence is reported as a reason so a caller can say what was looked for.
public static class DeployLiveDiscovery
{
    public sealed record Read(string? Problem, JsonObject Values)
    {
        public bool Found(string key)
            => Values[key]?.ToString() is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value);
    }

    public static Read ReadNow()
    {
        try
        {
            return ReadAsync(new AzureCliCredential(), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            return new Read($"live discovery could not sign in or read Azure ({ex.GetType().Name}: {ex.Message})", []);
        }
    }

    public static async Task<Read> ReadAsync(TokenCredential credential, CancellationToken cancellationToken)
    {
        var settings = DeclaredSettings.Load();
        if (settings.Problem is { } problem)
            return new Read($"{DeclaredSettings.FileName} could not be read ({problem})", []);

        string? tenantId = Text(settings.Root, "tenantId");
        string? subscriptionId = Text(settings.Root, "subscriptionId");
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(subscriptionId))
            return new Read($"{DeclaredSettings.FileName} does not declare tenantId and subscriptionId", []);

        var naming = DeployNaming.ReadFromAppSettings(out _);
        var configure = new ConfigureSettingsStore(_ => null, (_, _) => { });
        var context = DeployContextBuilder.Compose(
            tenantId.Trim(),
            subscriptionId.Trim(),
            "live",
            naming,
            signedInUser: null,
            Text(settings.Root, "storageAccountName"),
            configure);

        return await ReadAsync(credential, context, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Read> ReadAsync(TokenCredential credential, DeployContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(context);

        var values = SeedPermanentNames(context);

        await AddAzureValuesAsync(credential, context, values, cancellationToken).ConfigureAwait(false);
        await AddDataExplorerValuesAsync(credential, context, values, cancellationToken).ConfigureAwait(false);

        return new Read(null, values);
    }

    // A cluster that cannot be read leaves the keys absent, and the stores that need them say so when they start.
    private static async Task AddDataExplorerValuesAsync(TokenCredential credential, DeployContext context, JsonObject values, CancellationToken cancellationToken)
    {
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken).ConfigureAwait(false) is not { } located)
                return;

            values["dataExplorerName"] = DeployAzureDataExplorer.ClusterName(context);
            values["dataExplorerQueryUri"] = located.QueryUri;
            values["dataExplorerDatabase"] = located.DatabaseName;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }
    }

    private static JsonObject SeedPermanentNames(DeployContext context)
        => new()
        {
            ["location"] = context.Location,
            ["resourceGroupName"] = context.PermanentResourceGroupName,
            ["foundryAccountName"] = context.FoundryAccountName,
            ["foundryProjectName"] = context.FoundryProjectName,
            ["callHandlerName"] = context.CallHandlerName,
            ["keyVaultUri"] = context.KeyVaultUri,
            ["callHandlerStorageName"] = context.CallHandlerStorageName
        };

    private static async Task AddAzureValuesAsync(TokenCredential credential, DeployContext context, JsonObject values, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
        string group = context.PermanentResourceGroupName;

        if (await GetArmResourceAsync(http, context.SubscriptionId, $"resourcegroups/{Escape(group)}", "2024-03-01", cancellationToken).ConfigureAwait(false) is { } resourceGroup)
        {
            values["resourceGroupName"] = Text(resourceGroup, "name") ?? group;
            values["location"] = Text(resourceGroup, "location") ?? context.Location;
        }

        if (await GetGroupedArmResourceAsync(http, context, $"Microsoft.CognitiveServices/accounts/{Escape(context.FoundryAccountName)}", "2024-10-01", cancellationToken).ConfigureAwait(false) is { } foundry)
        {
            values["foundryAccountId"] = Text(foundry, "id");
            values["foundryAccountName"] = Text(foundry, "name") ?? context.FoundryAccountName;
        }

        if (await GetGroupedArmResourceAsync(http, context, $"Microsoft.CognitiveServices/accounts/{Escape(context.FoundryAccountName)}/projects/{Escape(context.FoundryProjectName)}", "2024-10-01", cancellationToken).ConfigureAwait(false) is { } project)
        {
            values["foundryProjectId"] = Text(project, "id");
            values["foundryProjectName"] = Text(project, "name") ?? context.FoundryProjectName;
        }

        if (await GetGroupedArmResourceAsync(http, context, $"Microsoft.Web/sites/{Escape(context.CallHandlerName)}", "2023-12-01", cancellationToken).ConfigureAwait(false) is { } callHandler)
        {
            values["callHandlerId"] = Text(callHandler, "id");
            values["callHandlerHost"] = PropertiesText(callHandler, "defaultHostName");
        }
    }

    private static async Task<JsonElement?> GetGroupedArmResourceAsync(HttpClient http, DeployContext context, string providerPath, string apiVersion, CancellationToken cancellationToken)
        => await GetArmResourceAsync(http, context.SubscriptionId, $"resourceGroups/{Escape(context.PermanentResourceGroupName)}/providers/{providerPath}", apiVersion, cancellationToken).ConfigureAwait(false);

    private static async Task<JsonElement?> GetArmResourceAsync(HttpClient http, string subscriptionId, string path, string apiVersion, CancellationToken cancellationToken)
    {
        string uri = $"{DeployArm.BaseUri}/subscriptions/{Escape(subscriptionId)}/{path}?api-version={Uri.EscapeDataString(apiVersion)}";
        using var response = await http.GetAsync(uri, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
            return null;

        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static JsonElement? Properties(JsonElement element)
        => element.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object ? properties : null;

    private static string? PropertiesText(JsonElement element, string key)
        => Properties(element) is { } properties ? Text(properties, key) : null;

    private static string? Text(JsonElement element, string key)
        => element.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static string? Text(JsonObject root, string key)
        => root[key]?.ToString() is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
}
