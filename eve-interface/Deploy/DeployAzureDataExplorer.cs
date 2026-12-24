using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;


namespace maas.Deploy;

// The Azure Data Explorer cluster that holds Eve's Kusto database.
// decision-the-data-explorer-row-confirms-every-point-it-sets
public sealed class DeployAzureDataExplorer : IDeployStep
{
    public const string StepId = "azure-data-explorer";

    private const string TemplateResource = "eve.Deploy.azure-data-explorer.json";
    private const string DatabaseTemplateResource = "eve.Deploy.azure-data-explorer-database.json";
    private const string ClusterApiVersion = "2023-08-15";
    private const string DeploymentApiVersion = "2021-04-01";

    // A new cluster takes ten to twenty minutes to provision, so the wait is long and says so as it goes.
    private static readonly TimeSpan ProvisionTimeout = TimeSpan.FromMinutes(40);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAzureDataExplorer(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? DeployResultKey => "dataExplorerName";

    public string? ExpectedName(DeployContext context) => ClusterName(context);

    public static string ClusterName(DeployContext context) => $"{context.ParentPrefix}{AzureResourceCodes.DataExplorerCluster}";

    public static string DatabaseName(DeployContext context) => $"{context.PermanentPrefix}{AzureResourceCodes.DataExplorerDatabase}";

    // Reading this many settings across ARM and the database takes longer than the default probe allows.
    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(120);

    // The ARM id the Prepare function reads and starts the cluster by, written to the function app as a setting.
    public static string ClusterResourceId(DeployContext context)
        => $"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}" +
           $"/providers/Microsoft.Kusto/clusters/{ClusterName(context)}";

    private static string ClusterPath(DeployContext context) => DeployArm.BaseUri + ClusterResourceId(context);

    private static string ClusterUri(DeployContext context) => $"{ClusterPath(context)}?api-version={ClusterApiVersion}";

    // Every point the row sets is read back here: the cluster's declared settings, then its principals and database from the template.
    // decision-a-probe-reports-what-it-saw-and-never-guesses
    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            var evidence = new List<string>();
            string template = ReadDatabaseTemplate();

            // The cluster and its declared settings.
            string uri = ClusterUri(context);
            using var response = await http.GetAsync(uri, cancellationToken);
            evidence.Add($"GET {uri} -> {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(ClusterName(context)).Showing([.. evidence]);

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                string detail = $"{(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}";
                return (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? DeployStepPresence.Denied($"{ClusterName(context)} could not be read - {detail}")
                    : DeployStepPresence.Unknown(detail)).Showing([.. evidence]);
            }

            var settings = DeployManifest.SettingsFor(StepId, context);
            var observed = ObserveCluster(body, settings);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);
            evidence.AddRange(PermanentResourceCheck.Explain(observed, settings));
            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                return DeployStepPresence.Differs($"{ClusterName(context)}: {verdict.Describe()}").Showing([.. evidence]);

            var (state, queryUri) = ReadCluster(body);
            evidence.Add($"state {state}, query URI {queryUri}");
            if (!string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase))
                return DeployStepPresence.Differs($"{ClusterName(context)} is {state}; Deploy starts it").Showing([.. evidence]);

            // The database and its retention, as the template declares them.
            string database = DatabaseName(context);
            using var databaseResponse = await http.GetAsync($"{ClusterPath(context)}/databases/{database}?api-version={ClusterApiVersion}", cancellationToken);
            evidence.Add($"database {database} -> {(int)databaseResponse.StatusCode}");
            if (databaseResponse.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing($"{ClusterName(context)} has no database {database}").Showing([.. evidence]);
            string databaseBody = await databaseResponse.Content.ReadAsStringAsync(cancellationToken);
            var databaseDifferences = DatabaseDifferences(template, databaseBody);
            evidence.AddRange(databaseDifferences.Count == 0 ? ["database retention and cache match the template"] : databaseDifferences);
            if (databaseDifferences.Count > 0)
                return DeployStepPresence.Differs($"{database}: {string.Join("; ", databaseDifferences)}").Showing([.. evidence]);

            // What the database holds is each table's and function's own row.
            return DeployStepPresence.Exists($"{ClusterName(context)}/{database}: settings and retention match").Showing([.. evidence]);
        });

    public static IReadOnlyDictionary<string, string?> ObserveCluster(string body, IReadOnlyList<PermanentSetting> settings)
    {
        using var document = JsonDocument.Parse(body);
        var observed = new Dictionary<string, string?>(StringComparer.Ordinal);
        // Azure omits a property left at its default, so an absent one reads as that default; a guard's expectation is its default.
        foreach (var setting in settings)
            observed[setting.Path] = PermanentResourceCheck.ReadPath(document.RootElement, setting.Path, setting.Kind == PermanentSettingKind.Guard ? setting.Expected : setting.AzureDefault);

        // Kusto reports its region by display name, "West US 3", where the deployment declares "westus3".
        if (observed.TryGetValue("location", out var location) && location is not null)
            observed["location"] = location.Replace(" ", string.Empty).ToLowerInvariant();
        return observed;
    }

    // Each database property the template sets that the live database does not carry, named with both values.
    public static IReadOnlyList<string> DatabaseDifferences(string template, string databaseBody)
    {
        using var templateDocument = JsonDocument.Parse(template);
        var declared = templateDocument.RootElement.GetProperty("resources").EnumerateArray()
            .First(resource => resource.GetProperty("type").GetString() == "Microsoft.Kusto/clusters/databases")
            .GetProperty("properties");

        using var liveDocument = JsonDocument.Parse(databaseBody);
        var live = liveDocument.RootElement.TryGetProperty("properties", out var properties) ? properties : default;

        return declared.EnumerateObject()
            .Select(property => (property.Name, Expected: property.Value.ToString(),
                Observed: live.ValueKind == JsonValueKind.Object && live.TryGetProperty(property.Name, out var found) ? found.ToString() : null))
            .Where(pair => !string.Equals(pair.Expected, pair.Observed, StringComparison.OrdinalIgnoreCase))
            .Select(pair => $"{pair.Name} is {pair.Observed ?? "absent"}, expected {pair.Expected}")
            .ToArray();
    }

    // While a cluster is stopped, stopping or starting, Azure withdraws its host name, so a read of the database cannot answer and is not sent.
    public static bool HostAnswers(string state)
        => state is not ("Stopped" or "Stopping" or "Starting");

    public static (string State, string QueryUri) ReadCluster(string body)
    {
        using var document = JsonDocument.Parse(body);
        var properties = document.RootElement.GetProperty("properties");
        string state = properties.TryGetProperty("state", out var s) ? s.GetString() ?? "unknown" : "unknown";
        string queryUri = properties.TryGetProperty("uri", out var u) ? u.GetString() ?? string.Empty : string.Empty;
        return (state, queryUri);
    }

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        var credential = _credentialFactory(context.TenantId);

        try
        {
            // Started first as well as after, because a stopped cluster refuses the template's changes.
            await StartIfStoppedAsync(context, credential, log, cancellationToken);
            // A shared cluster is prod's and left as it is; a test instance writes only its own database on it.
            string queryUri = context.SharesParents
                ? $"https://{ClusterName(context)}.{context.Location}.kusto.windows.net"
                : await DeployTemplateAsync(context, credential, log, cancellationToken);
            string database = DatabaseName(context);
            await DeployDatabaseAsync(context, credential, log, cancellationToken);
            await StartIfStoppedAsync(context, credential, log, cancellationToken);

            // Every table and function is a child row of its own, after Role Assignment You Data Explorer admits you.
            string summary = $"{ClusterName(context)}/{database} is running";
            log.Success(summary);
            return DeployStepResult.Ok(summary, Outputs(context, queryUri));
        }
        catch (OperationCanceledException)
        {
            log.Error($"{ClusterName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{ClusterName(context)} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    private static Dictionary<string, string> Outputs(DeployContext context, string queryUri) => new()
    {
        ["Name"] = ClusterName(context),
        ["Query URI"] = queryUri,
        ["Database"] = DatabaseName(context)
    };

    private async Task<string> DeployTemplateAsync(
        DeployContext context,
        TokenCredential credential,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

        // One stable name, so re-running replaces the same deployment record rather than adding one per run.
        string deploymentName = ClusterName(context);
        string deploymentUri =
            $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourcegroups/{context.ParentResourceGroupName}" +
            $"/providers/Microsoft.Resources/deployments/{deploymentName}?api-version={DeploymentApiVersion}";

        var body = DeploymentBody(ReadTemplate(), ClusterName(context), context.Location);

        log.Step($"Deploying the ARM template for {ClusterName(context)} as {deploymentName}");
        using (var put = await http.PutAsync(deploymentUri, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), cancellationToken))
        {
            if (!put.IsSuccessStatusCode)
                throw new InvalidOperationException($"The ARM deployment was refused: {(int)put.StatusCode} {DeployArm.Trim(await put.Content.ReadAsStringAsync(cancellationToken))}");
        }

        var started = DateTimeOffset.UtcNow;
        for (int read = 1; ; read++)
        {
            await Task.Delay(ArmTemplateDeployment.WaitBefore(read), cancellationToken);

            using var get = await http.GetAsync(deploymentUri, cancellationToken);
            string text = await get.Content.ReadAsStringAsync(cancellationToken);
            var (state, queryUri, _) = ReadDeployment(text);

            if (string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase))
            {
                log.Detail($"{deploymentName} succeeded after {(DateTimeOffset.UtcNow - started).TotalMinutes:0.0} minutes; query URI {queryUri}");
                return queryUri;
            }

            if (state is "Failed" or "Canceled")
                throw await ArmTemplateDeployment.FailureAsync(http, deploymentUri, deploymentName, text, cancellationToken);

            if (DateTimeOffset.UtcNow - started > ProvisionTimeout)
                throw new TimeoutException($"The ARM deployment {deploymentName} was still {state} after {ProvisionTimeout.TotalMinutes:0} minutes.");

            log.Detail($"{deploymentName} is {state} after {(DateTimeOffset.UtcNow - started).TotalMinutes:0.0} minutes");
        }
    }

    // The database is its own template, deployed once the cluster it belongs to has succeeded.
    private static async Task DeployDatabaseAsync(DeployContext context, TokenCredential credential, IDeployStepLog log, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
        var body = DatabaseDeploymentBody(ReadDatabaseTemplate(), ClusterName(context), context.Location, DatabaseName(context));
        await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, $"{ClusterName(context)}-{DatabaseName(context)}", body, TimeSpan.FromMinutes(10), log, cancellationToken);
    }

    // Auto-stop, or anything else, may have parked the cluster, and an ARM deployment does not wake it, so Deploy does.
    private static async Task StartIfStoppedAsync(DeployContext context, TokenCredential credential, IDeployStepLog log, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
        await WaitUntilRunningAsync(ClusterName(context), () => ReadStateAsync(http, context, cancellationToken), () => StartAsync(http, context, cancellationToken),
            log, wait => Task.Delay(wait, cancellationToken));
    }

    // Asked when a row or a health question failed: true when the cluster was stopped and runs again now, so what failed is worth asking once more.
    // A state that answers is left alone, so a failure that is not the stop costs one read.
    internal static async Task<bool> ResumeIfStoppedAsync(DeployContext context, TokenCredential credential, IDeployStepLog log, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
        if (await ReadStateAsync(http, context, cancellationToken) is not { } state || HostAnswers(state))
            return false;

        log.Step($"{ClusterName(context)} is {state}, the nightly stop; waiting for it to run before going on");
        return await WaitUntilRunningAsync(ClusterName(context), () => ReadStateAsync(http, context, cancellationToken), () => StartAsync(http, context, cancellationToken),
            log, wait => Task.Delay(wait, cancellationToken));
    }

    // Null when there is no cluster yet.
    private static async Task<string?> ReadStateAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        using var get = await http.GetAsync(ClusterUri(context), cancellationToken);
        return get.StatusCode == HttpStatusCode.NotFound ? null : ReadCluster(await get.Content.ReadAsStringAsync(cancellationToken)).State;
    }

    private static async Task StartAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        using var start = await http.PostAsync($"{ClusterPath(context)}/start?api-version={ClusterApiVersion}", null, cancellationToken);
        if (!start.IsSuccessStatusCode)
            throw new InvalidOperationException($"{ClusterName(context)} could not be started: {(int)start.StatusCode} {DeployArm.Trim(await start.Content.ReadAsStringAsync(cancellationToken))}");
    }

    // Starts the cluster once, when it reads Stopped, and returns true once it runs; false when there is none.
    internal static async Task<bool> WaitUntilRunningAsync(string cluster, Func<Task<string?>> readState, Func<Task> start, IDeployStepLog log, Func<TimeSpan, Task> wait)
    {
        var waited = TimeSpan.Zero;
        bool asked = false;

        while (true)
        {
            if (await readState() is not { } state)
                return false;
            if (string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase))
                return true;

            if (!asked && string.Equals(state, "Stopped", StringComparison.OrdinalIgnoreCase))
            {
                log.Step($"{cluster} is stopped; starting it");
                await start();
                asked = true;
            }

            if (waited >= ProvisionTimeout)
                throw new TimeoutException($"{cluster} was still {state} after {ProvisionTimeout.TotalMinutes:0} minutes.");

            log.Detail($"{cluster} is {state}; waiting for Running");
            await wait(PollInterval);
            waited += PollInterval;
        }
    }

    public static JsonObject DeploymentBody(string template, string clusterName, string location)
        => ArmTemplateDeployment.Body(template, new Dictionary<string, string> { ["clusterName"] = clusterName, ["location"] = location });

    public static JsonObject DatabaseDeploymentBody(string template, string clusterName, string location, string databaseName)
        => ArmTemplateDeployment.Body(template, new Dictionary<string, string> { ["clusterName"] = clusterName, ["databaseName"] = databaseName, ["location"] = location });

    public static (string State, string QueryUri, string Error) ReadDeployment(string body)
    {
        using var document = JsonDocument.Parse(body);
        var properties = document.RootElement.TryGetProperty("properties", out var p) ? p : default;
        if (properties.ValueKind != JsonValueKind.Object)
            return ("unknown", string.Empty, DeployArm.Trim(body));

        string state = properties.TryGetProperty("provisioningState", out var s) ? s.GetString() ?? "unknown" : "unknown";
        string queryUri = properties.TryGetProperty("outputs", out var outputs)
            && outputs.TryGetProperty("queryUri", out var q)
            && q.TryGetProperty("value", out var v)
                ? v.GetString() ?? string.Empty
                : string.Empty;
        string error = properties.TryGetProperty("error", out var e) ? e.GetRawText() : string.Empty;
        return (state, queryUri, error);
    }

    public static string ReadTemplate() => ArmTemplateDeployment.ReadEmbedded(TemplateResource);

    public static string ReadDatabaseTemplate() => ArmTemplateDeployment.ReadEmbedded(DatabaseTemplateResource);
}
