using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using maas.Diagnostics;


namespace maas.Deploy;

// Deploys one embedded ARM template under a stable deployment name and waits for it, for the rows whose resource is declared in a template.
public static class ArmTemplateDeployment
{
    private const string DeploymentApiVersion = "2021-04-01";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    // Most deployments finish within a few seconds and many run one after another, so the looks start close and grow; every ten seconds is still among them.
    // decision-a-deploy-looks-soon-and-then-less-often
    public static TimeSpan WaitBefore(int read) => TimeSpan.FromSeconds(read switch { 0 => 0, 1 or 2 => 2, 3 or 4 => 3, <= 8 => 5, _ => PollInterval.TotalSeconds });

    // ARM refuses a PUT over a deployment of the same name that is still running with 409 and the code DeploymentActive.
    public static bool IsDeploymentActive(int statusCode, string body)
        => statusCode == 409 && body.Contains("\"DeploymentActive\"", StringComparison.Ordinal);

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

    // What KeepChangedModules leaves: the template to deploy, how many modules it holds of how many there were, and every module's digest to keep.
    public sealed record ModulePlan(JsonObject Template, IReadOnlyList<string> Written, int Total, IReadOnlyList<string> Digests);

    // Each nested deployment costs seconds of ARM's own time however small, so a template of many chained modules drops those whose digest was
    // published last time, and a module that depended on a dropped one depends on what that one depended on, keeping the chain's order.
    public static ModulePlan KeepChangedModules(string template, IReadOnlyDictionary<string, string> parameters, IReadOnlySet<string>? published)
    {
        var root = JsonNode.Parse(template)!.AsObject();
        var modules = new List<(string Key, JsonObject Resource, List<string> DependsOn, string Digest)>();
        var resources = root["resources"];
        IEnumerable<(string Key, JsonObject Resource)> all = resources switch
        {
            JsonObject symbolic => symbolic.Select(pair => (pair.Key, pair.Value!.AsObject())).ToList(),
            JsonArray array => array.Select(node => (node!["name"]!.GetValue<string>(), node!.AsObject())).ToList(),
            _ => Array.Empty<(string, JsonObject)>()
        };
        foreach (var (key, resource) in all)
        {
            if (resource["type"]?.GetValue<string>() != "Microsoft.Resources/deployments")
                continue;
            string text = resource.ToJsonString();
            // System.Text.Json writes an apostrophe as \u0027, so a parameter is found by either spelling.
            var named = parameters.Where(pair => text.Contains($"parameters('{pair.Key}')", StringComparison.Ordinal)
                || text.Contains($"parameters(\\u0027{pair.Key}\\u0027)", StringComparison.Ordinal)).OrderBy(pair => pair.Key, StringComparer.Ordinal);
            string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
                key + "\n" + text + "\n" + string.Join("\n", named.Select(pair => pair.Key + "=" + pair.Value)))))[..8].ToLowerInvariant();
            var dependsOn = (resource["dependsOn"] as JsonArray)?.Select(node => node!.GetValue<string>()).ToList() ?? new List<string>();
            modules.Add((key, resource, dependsOn, digest));
        }

        bool symbolicForm = resources is JsonObject;
        // In the array form a module is named by an expression, and a dependency on it is resourceId over that same expression.
        string Inner(string key) => key.StartsWith('[') && key.EndsWith(']') ? key[1..^1] : $"'{key}'";
        string? Target(string dependency) => symbolicForm
            ? modules.Any(module => module.Key == dependency) ? dependency : null
            : modules.Select(module => module.Key).FirstOrDefault(key => dependency.Contains(Inner(key), StringComparison.Ordinal));
        string Reference(string key) => symbolicForm ? key : $"[resourceId('Microsoft.Resources/deployments', {Inner(key)})]";

        var dropped = published is null
            ? new HashSet<string>()
            : modules.Where(module => published.Contains(module.Digest)).Select(module => module.Key).ToHashSet();

        HashSet<string> Expand(string key, HashSet<string> seen)
        {
            var through = new HashSet<string>();
            if (!seen.Add(key))
                return through;
            foreach (string dependency in modules.First(module => module.Key == key).DependsOn)
            {
                string? target = Target(dependency);
                if (target is null)
                    continue;
                if (dropped.Contains(target))
                    through.UnionWith(Expand(target, seen));
                else
                    through.Add(target);
            }
            return through;
        }

        foreach (var module in modules.Where(module => !dropped.Contains(module.Key)))
        {
            if (!module.DependsOn.Select(Target).Any(target => target is not null && dropped.Contains(target)))
                continue;
            var kept = module.DependsOn.Where(dependency => Target(dependency) is null).ToList();
            kept.AddRange(Expand(module.Key, new HashSet<string>()).Select(Reference));
            module.Resource["dependsOn"] = new JsonArray(kept.Select(reference => (JsonNode?)JsonValue.Create(reference)).ToArray());
        }

        if (resources is JsonObject symbolicResources)
            foreach (string key in dropped)
                symbolicResources.Remove(key);
        else if (resources is JsonArray arrayResources)
            foreach (var module in modules.Where(module => dropped.Contains(module.Key)))
                arrayResources.Remove(module.Resource);

        return new ModulePlan(root, modules.Where(module => !dropped.Contains(module.Key)).Select(module => module.Key).ToList(), modules.Count,
            modules.Select(module => module.Digest).ToList());
    }

    // Each property the template declares for a resource type that the live resource does not carry, named with both values.
    public static IReadOnlyList<string> Differences(string template, string type, string liveBody, IReadOnlyDictionary<string, JsonNode?>? parameters = null)
    {
        using var liveDocument = JsonDocument.Parse(liveBody);
        JsonElement? live = liveDocument.RootElement.TryGetProperty("properties", out var properties) ? properties : null;
        var differences = new List<string>();
        Compare(Declared(template, type)["properties"]!, live, "");
        return differences;

        void Compare(JsonNode expected, JsonElement? found, string path)
        {
            if (expected is JsonObject declared)
            {
                foreach (var (name, value) in declared)
                    Compare(value!, found is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(name, out var child) ? child : null,
                        path.Length == 0 ? name : $"{path}.{name}");
                return;
            }
            string wanted = Resolve(expected.ToString(), parameters);
            string? observed = found?.ToString();
            // A resource's id is known here by its type and name; ARM's answer puts the subscription and the group before them.
            bool same = wanted.StartsWith("/providers/", StringComparison.Ordinal)
                ? observed?.EndsWith(wanted, StringComparison.OrdinalIgnoreCase) == true
                : string.Equals(wanted, observed, StringComparison.OrdinalIgnoreCase);
            if (!same)
                differences.Add($"{path} is {observed ?? "absent"}, expected {wanted}");
        }
    }

    private static JsonObject Declared(string template, string type)
        => JsonNode.Parse(template)!["resources"]!.AsArray().Select(resource => resource!.AsObject()).First(resource => resource["type"]!.GetValue<string>() == type);

    // The two expressions the compared templates use; any other stays as written, matches nothing live, and so is a difference.
    private static string Resolve(string value, IReadOnlyDictionary<string, JsonNode?>? parameters)
    {
        string? Parameter(string name) => parameters is not null && parameters.TryGetValue(name, out var given) ? given?.ToString() : null;
        var parameter = Regex.Match(value, @"^\[parameters\('(\w+)'\)\]$");
        if (parameter.Success)
            return Parameter(parameter.Groups[1].Value) ?? value;
        var resource = Regex.Match(value, @"^\[resourceId\('([\w./]+)', parameters\('(\w+)'\)\)\]$");
        return resource.Success && Parameter(resource.Groups[2].Value) is { } name ? $"/providers/{resource.Groups[1].Value}/{name}" : value;
    }

    // ARM takes over a minute to write a private endpoint that is already there, so a resource that stands as its template declares is left alone;
    // one that is missing, unfinished, different or unreadable is deployed. decision-a-deploy-writes-only-what-differs-from-what-stands
    public static async Task<bool> DeployIfDifferentAsync(
        HttpClient http,
        DeployContext context,
        string deploymentName,
        string resourceId,
        string type,
        string template,
        IReadOnlyDictionary<string, JsonNode?> parameters,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken,
        bool underParents = false)
    {
        string? reason = await WhyDeployedAsync(http, resourceId, type, template, parameters, cancellationToken);
        if (reason is null)
        {
            log.Detail($"{deploymentName} stands as declared; not written again");
            return false;
        }
        log.Detail($"{deploymentName} is written because {reason}");
        var body = Body(template, parameters);
        await (underParents
            ? DeployUnderParentsAsync(http, context, deploymentName, body, timeout, log, cancellationToken)
            : DeployAsync(http, context, deploymentName, body, timeout, log, cancellationToken));
        return true;
    }

    private static async Task<string?> WhyDeployedAsync(HttpClient http, string resourceId, string type, string template,
        IReadOnlyDictionary<string, JsonNode?> parameters, CancellationToken cancellationToken)
    {
        try
        {
            string version = Declared(template, type)["apiVersion"]!.GetValue<string>();
            using var response = await http.GetAsync($"{DeployArm.BaseUri}{resourceId}?api-version={version}", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return $"reading it answered {(int)response.StatusCode}";
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("properties", out var properties) && properties.TryGetProperty("provisioningState", out var state)
                && !string.Equals(state.GetString(), "Succeeded", StringComparison.OrdinalIgnoreCase))
                return $"it is {state.GetString()}";
            var differences = Differences(template, type, body, parameters);
            return differences.Count == 0 ? null : string.Join("; ", differences);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return $"it could not be read ({exception.Message})";
        }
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
    // both let either run's poll read the other's deployment. incident-two-instances-shared-one-deployment-name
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

    public static async Task DeployToAsync(
        HttpClient http,
        string uri,
        string deploymentName,
        JsonObject body,
        TimeSpan timeout,
        IDeployStepLog log,
        CancellationToken cancellationToken,
        TimeProvider? clock = null)
    {
        clock ??= DeployArm.Drill.Value?.Clock ?? TimeProvider.System;
        log.Step($"Deploying the ARM template as {deploymentName}");
        var started = clock.GetUtcNow();
        while (true)
        {
            using var put = await http.PutAsync(uri, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), cancellationToken);
            if (put.IsSuccessStatusCode)
                break;
            string refusal = await put.Content.ReadAsStringAsync(cancellationToken);
            // A deploy before this one that lost its poll leaves its deployment running under the same name, so this one waits it out, for as long
            // as the row's own timeout, since a full gateway deployment takes over sixteen minutes.
            if (IsDeploymentActive((int)put.StatusCode, refusal) && clock.GetUtcNow() - started <= timeout)
            {
                log.Detail($"{deploymentName} is still running from an earlier deploy; waiting for it to end");
                await Task.Delay(PollInterval, clock, cancellationToken);
                continue;
            }
            // A gateway's page in place of ARM's answer says nothing of the write, and writing again is safe: one that did arrive reads as active above.
            if ((int)put.StatusCode >= 500 && !IsStateReply(refusal) && clock.GetUtcNow() - started <= timeout)
            {
                log.Detail($"{deploymentName}: writing it came back {(int)put.StatusCode} with no answer from ARM; writing again");
                await Task.Delay(PollInterval, clock, cancellationToken);
                continue;
            }
            throw new InvalidOperationException($"The ARM deployment {deploymentName} was refused: {(int)put.StatusCode} {DeployArm.Trim(refusal)}");
        }

        // Asked at once and then every interval, since a small deployment such as one role assignment has often finished by the first read.
        started = clock.GetUtcNow();
        string? said = null;
        for (int read = 0; ; read++)
        {
            if (read > 0)
                await Task.Delay(WaitBefore(read), clock, cancellationToken);
            // A read lost in transit is read again: the deployment runs on in ARM, and giving up leaves the next deploy refused as DeploymentActive.
            string reply;
            int status;
            try
            {
                using var get = await http.GetAsync(uri, cancellationToken);
                status = (int)get.StatusCode;
                reply = await get.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (Exception ex) when (FailureChain.IsConnectionFailure(ex) && !cancellationToken.IsCancellationRequested && clock.GetUtcNow() - started <= timeout)
            {
                log.Detail($"{deploymentName}: reading its state failed ({ex.Message}); reading again");
                continue;
            }
            // A gateway between here and ARM can answer with its own HTML error page, which says nothing about the deployment, so it is read again.
            if (!IsStateReply(reply))
            {
                if (clock.GetUtcNow() - started > timeout)
                    throw new TimeoutException($"The ARM deployment {deploymentName} gave no state for {timeout.TotalMinutes:0} minutes; its last read came back {status}.");
                log.Detail($"{deploymentName}: reading its state came back {status} with no state; reading again");
                continue;
            }
            var (state, _) = ReadState(reply);

            if (string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase))
            {
                log.Detail($"{deploymentName} succeeded after {(clock.GetUtcNow() - started).TotalSeconds:0} seconds");
                return;
            }

            if (state is "Failed" or "Canceled")
                throw await FailureAsync(http, uri, deploymentName, reply, cancellationToken);

            if (clock.GetUtcNow() - started > timeout)
                throw new TimeoutException($"The ARM deployment {deploymentName} was still {state} after {timeout.TotalMinutes:0} minutes.");

            // The close looks at the start say nothing new, so only a changed state or a long wait is a line.
            if (state != said || WaitBefore(read) >= PollInterval)
                log.Detail($"{deploymentName} is {state}");
            said = state;
        }
    }

    public static async Task<Exception> FailureAsync(HttpClient http, string deploymentUri, string deploymentName, string stateReply, CancellationToken cancellationToken)
        => new InvalidOperationException(FailureMessage(deploymentName, stateReply, await FailedOperationsAsync(http, deploymentUri, depth: 0, cancellationToken)));

    // ARM's own error on a failed deployment says only "list deployment operations", so the operations are read and a nested deployment's followed,
    // to name the resource that failed and why; a read that fails adds nothing rather than hide the deployment's own error.
    private static async Task<string> FailedOperationsAsync(HttpClient http, string deploymentUri, int depth, CancellationToken cancellationToken)
    {
        try
        {
            int query = deploymentUri.IndexOf('?');
            string operationsUri = (query < 0 ? deploymentUri : deploymentUri[..query]) + $"/operations?api-version={DeploymentApiVersion}";
            using var response = await http.GetAsync(operationsUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return string.Empty;

            var parts = new List<string>();
            foreach (var operation in FailedOperations(await response.Content.ReadAsStringAsync(cancellationToken)))
            {
                string nested = operation.IsDeployment && depth < 3 && operation.Id.Length > 0
                    ? await FailedOperationsAsync(http, $"{DeployArm.BaseUri}{operation.Id}?api-version={DeploymentApiVersion}", depth + 1, cancellationToken)
                    : string.Empty;
                parts.Add(nested.Length > 0 ? nested : operation.Line);
            }
            return string.Join(" | ", parts.Distinct().Take(6));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return string.Empty;
        }
    }

    public sealed record FailedOperation(string ResourceType, string ResourceName, string Id, string Message)
    {
        public bool IsDeployment => string.Equals(ResourceType, "Microsoft.Resources/deployments", StringComparison.OrdinalIgnoreCase);

        // Only the last parts of the names, and Azure's reason on one line, since Logs keep one line of 200 characters and the reason must be in it.
        public string Line
            => $"{LastParts(ResourceType, 1)} {LastParts(ResourceName, 2)}: {ScriptPreamble.Replace(string.Join(' ', Message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), string.Empty)}";

        // Data Explorer's words before the command that failed, which filled the line and cut the command off.
        private static readonly System.Text.RegularExpressions.Regex ScriptPreamble = new(@"^\w+: \[\w+\] Failed to execute script on database '[^']*'\. Here is a list of the commands that failed: ", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static string LastParts(string path, int count) => string.Join('/', path.Split('/').TakeLast(count));
    }

    // Each failed operation in a deployment's operations list, with the innermost message its status gives.
    public static IReadOnlyList<FailedOperation> FailedOperations(string body)
    {
        using var document = JsonDocument.Parse(body);
        var failed = new List<FailedOperation>();
        if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            return failed;

        foreach (var operation in value.EnumerateArray())
        {
            if (!operation.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
                continue;
            if (!properties.TryGetProperty("provisioningState", out var state) || !string.Equals(state.GetString(), "Failed", StringComparison.OrdinalIgnoreCase))
                continue;

            var target = properties.TryGetProperty("targetResource", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            string Read(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() ?? string.Empty : string.Empty;
            string message = properties.TryGetProperty("statusMessage", out var status) ? InnermostMessage(status) : string.Empty;
            failed.Add(new FailedOperation(Read(target, "resourceType"), Read(target, "resourceName"), Read(target, "id"), message));
        }
        return failed;
    }

    private static string InnermostMessage(JsonElement status)
    {
        if (status.ValueKind == JsonValueKind.String)
            return status.GetString() ?? string.Empty;
        if (status.ValueKind != JsonValueKind.Object)
            return status.GetRawText();

        var error = status.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e : status;
        if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array && details.GetArrayLength() > 0)
        {
            string inner = InnermostMessage(details[0]);
            if (inner.Length > 0)
                return inner;
        }
        string code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty : string.Empty;
        string message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;
        return code.Length == 0 ? message : $"{code}: {message}";
    }

    // True when a poll's reply is JSON, ARM's own answer, rather than a page from something in between.
    public static bool IsStateReply(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // The failed operations lead, since Logs keep only the first 200 characters of a link and ARM's own error is a generic pointer to them;
    // the deployment's own name, the error's code and the correlation id come last, so a cut drops them first.
    public static string FailureMessage(string deploymentName, string stateReply, string failedOperations)
    {
        var (state, error) = ReadState(stateReply);
        if (failedOperations.Length == 0)
            return $"The ARM deployment {deploymentName} ended {state}: {error}";

        using var document = JsonDocument.Parse(stateReply);
        var properties = document.RootElement.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
        string Read(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() ?? string.Empty : string.Empty;
        string code = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("error", out var e) ? Read(e, "code") : string.Empty;
        string correlation = Read(properties, "correlationId");
        string tail = string.Join(", ", new[] { $"deployment {deploymentName}", code, correlation.Length == 0 ? string.Empty : $"correlation {correlation}" }.Where(part => part.Length > 0));
        return $"ARM {state} at {failedOperations}; {tail}";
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
