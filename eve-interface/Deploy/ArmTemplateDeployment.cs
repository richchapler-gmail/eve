using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// Deploys one embedded ARM template under a stable deployment name and waits for it, for the rows whose resource is declared in a template.
public static class ArmTemplateDeployment
{
    private const string DeploymentApiVersion = "2021-04-01";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    public static string ReadEmbedded(string logicalName)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"The embedded ARM template {logicalName} was not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static JsonObject Body(string template, IReadOnlyDictionary<string, string> parameters)
    {
        var values = new JsonObject();
        foreach (var (name, value) in parameters)
            values[name] = new JsonObject { ["value"] = value };

        return new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["mode"] = "Incremental",
                ["template"] = JsonNode.Parse(template),
                ["parameters"] = values
            }
        };
    }

    // For a template whose parameters are objects or numbers as well as strings, such as a pipeline definition built in C#.
    public static JsonObject Body(string template, IReadOnlyDictionary<string, JsonNode?> parameters)
    {
        var values = new JsonObject();
        foreach (var (name, value) in parameters)
            values[name] = new JsonObject { ["value"] = value?.DeepClone() };

        return new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["mode"] = "Incremental",
                ["template"] = JsonNode.Parse(template),
                ["parameters"] = values
            }
        };
    }

    // One stable name, so re-running replaces the same deployment record rather than adding one per run.
    public static Task DeployAsync(
        HttpClient http,
        DeployContext context,
        string deploymentName,
        JsonObject body,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken)
        => DeployAsync(http, context.SubscriptionId, context.PermanentResourceGroupName, deploymentName, body, timeout, log, cancellationToken);

    // Into the group the shared parents live in, for a template that writes under the gateway, the Event Hub namespace or the cluster.
    public static Task DeployUnderParentsAsync(
        HttpClient http,
        DeployContext context,
        string deploymentName,
        JsonObject body,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken)
        => DeployAsync(http, context.SubscriptionId, context.ParentResourceGroupName, SharedGroupDeploymentName(context, deploymentName), body, timeout, log, cancellationToken);

    // Prod and a test instance deploy into the shared parents' group at once, so each instance's record there carries its own prefix; one name for
    // both let either run's poll read the other's deployment. eve-documentation/DECISIONS.md#incident-two-instances-shared-one-deployment-name
    public static string SharedGroupDeploymentName(DeployContext context, string deploymentName)
    {
        string prefix = context.PermanentPrefix + "-";
        string name = deploymentName.StartsWith(prefix, StringComparison.Ordinal) ? deploymentName : prefix + deploymentName;
        return name.Length <= 64 ? name : name[..64];
    }

    // Into a named group, for a template scoped to a resource outside the instance's own group, as a grant on another instance's group is.
    public static Task DeployAsync(
        HttpClient http,
        string subscriptionId,
        string resourceGroup,
        string deploymentName,
        JsonObject body,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken)
        => DeployToAsync(http,
            $"{DeployArm.BaseUri}/subscriptions/{subscriptionId}/resourcegroups/{resourceGroup}/providers/Microsoft.Resources/deployments/{deploymentName}?api-version={DeploymentApiVersion}",
            deploymentName, body, timeout, log, cancellationToken);

    // At the subscription, for a template that makes a resource group; ARM asks where to keep the deployment's record, which is the region.
    public static Task DeployAtSubscriptionAsync(
        HttpClient http,
        string subscriptionId,
        string location,
        string deploymentName,
        JsonObject body,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        body["location"] = location;
        return DeployToAsync(http,
            $"{DeployArm.BaseUri}/subscriptions/{subscriptionId}/providers/Microsoft.Resources/deployments/{deploymentName}?api-version={DeploymentApiVersion}",
            deploymentName, body, timeout, log, cancellationToken);
    }

    private static async Task DeployToAsync(
        HttpClient http,
        string uri,
        string deploymentName,
        JsonObject body,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        log.Step($"Deploying the ARM template as {deploymentName}");
        using (var put = await http.PutAsync(uri, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), cancellationToken))
        {
            if (!put.IsSuccessStatusCode)
                throw new InvalidOperationException($"The ARM deployment {deploymentName} was refused: {(int)put.StatusCode} {DeployArm.Trim(await put.Content.ReadAsStringAsync(cancellationToken))}");
        }

        // Asked at once and then every interval, since a small deployment such as one role assignment has often finished by the first read.
        var started = DateTimeOffset.UtcNow;
        for (int read = 0; ; read++)
        {
            if (read > 0)
                await Task.Delay(PollInterval, cancellationToken);
            using var get = await http.GetAsync(uri, cancellationToken);
            var (state, error) = ReadState(await get.Content.ReadAsStringAsync(cancellationToken));

            if (string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase))
            {
                log.Detail($"{deploymentName} succeeded after {(DateTimeOffset.UtcNow - started).TotalSeconds:0} seconds");
                return;
            }

            if (state is "Failed" or "Canceled")
                throw new InvalidOperationException($"The ARM deployment {deploymentName} ended {state}: {error}");

            if (DateTimeOffset.UtcNow - started > timeout)
                throw new TimeoutException($"The ARM deployment {deploymentName} was still {state} after {timeout.TotalMinutes:0} minutes.");

            log.Detail($"{deploymentName} is {state}");
        }
    }

    public static (string State, string Error) ReadState(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return ("unknown", DeployArm.Trim(body));

        string state = properties.TryGetProperty("provisioningState", out var s) ? s.GetString() ?? "unknown" : "unknown";
        string error = properties.TryGetProperty("error", out var e) ? e.GetRawText() : string.Empty;
        return (state, error);
    }
}
