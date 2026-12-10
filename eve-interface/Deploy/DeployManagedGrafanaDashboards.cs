using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Deploy;

// The Data Explorer data source and every dashboard file, published to Managed Grafana through its own API as the signed-in person.
// eve-documentation/DECISIONS.md#decision-dashboards-are-grafana-files-deploy-all-publishes
public sealed class DeployManagedGrafanaDashboards : IDeployStep
{
    public const string StepId = "managed-grafana-dashboards";
    private const string ClusterApiVersion = "2023-08-15";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployManagedGrafanaDashboards(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? DeployResultKey => null;

    // Its lineage is the files it publishes, so a changed dashboard runs this row and nothing else.
    public string? Publishes(DeployContext context)
        => string.Join("\n", GrafanaDashboardFiles.All().Select(file => $"{file.Uid} {file.Fingerprint}"));

    public string? ExpectedName(DeployContext context) => $"{GrafanaDashboardFiles.All().Count} dashboards";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(90);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var evidence = new List<string>();
            var credential = _credentialFactory(context.TenantId);
            var (endpoint, clusterUri, why) = await ReadAddressesAsync(credential, context, evidence, cancellationToken);
            if (endpoint is null || clusterUri is null)
                return DeployStepPresence.Missing(why).Showing([.. evidence]);

            using var grafana = await GrafanaClientAsync(credential, endpoint, cancellationToken);
            string database = DeployAzureDataExplorer.DatabaseName(context);
            using (var source = await grafana.GetAsync($"api/datasources/uid/{GrafanaDashboardFiles.DataSourceUid}", cancellationToken))
            {
                evidence.Add($"GET data source {GrafanaDashboardFiles.DataSourceUid} -> {(int)source.StatusCode}");
                if (source.StatusCode == HttpStatusCode.NotFound)
                    return DeployStepPresence.Missing("the Data Explorer data source").Showing([.. evidence]);
                if (!source.IsSuccessStatusCode)
                    return DeployStepPresence.Unknown($"Grafana answered {(int)source.StatusCode} for the data source").Showing([.. evidence]);
                if (!GrafanaDashboardFiles.DataSourceIsCurrent(await source.Content.ReadAsStringAsync(cancellationToken), clusterUri, database))
                    return DeployStepPresence.Differs("the data source names another cluster or database").Showing([.. evidence]);
            }

            var stale = new List<string>();
            foreach (var file in GrafanaDashboardFiles.All())
            {
                using var live = await grafana.GetAsync($"api/dashboards/uid/{file.Uid}", cancellationToken);
                evidence.Add($"GET dashboard {file.Uid} -> {(int)live.StatusCode}");
                if (!live.IsSuccessStatusCode || !GrafanaDashboardFiles.IsCurrent(await live.Content.ReadAsStringAsync(cancellationToken), file))
                    stale.Add(file.Title);
            }

            return stale.Count == 0
                ? DeployStepPresence.Exists($"{GrafanaDashboardFiles.All().Count} dashboards match their files").Showing([.. evidence])
                : DeployStepPresence.Differs($"to publish: {string.Join(", ", stale)}").Showing([.. evidence]);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var evidence = new List<string>();
            var credential = _credentialFactory(context.TenantId);
            var (endpoint, clusterUri, why) = await ReadAddressesAsync(credential, context, evidence, cancellationToken);
            if (endpoint is null || clusterUri is null)
            {
                log.Error(why);
                return DeployStepResult.Failed(why);
            }

            using var grafana = await SignedInGrafanaAsync(credential, endpoint, log, cancellationToken);
            string database = DeployAzureDataExplorer.DatabaseName(context);
            await PutDataSourceAsync(grafana, clusterUri, database, log, cancellationToken);

            var files = GrafanaDashboardFiles.All();
            int published = 0;
            foreach (var file in files)
            {
                using (var live = await grafana.GetAsync($"api/dashboards/uid/{file.Uid}", cancellationToken))
                    if (live.IsSuccessStatusCode && GrafanaDashboardFiles.IsCurrent(await live.Content.ReadAsStringAsync(cancellationToken), file))
                        continue;

                using var sent = await grafana.PostAsync("api/dashboards/db", Json(GrafanaDashboardFiles.PublishBody(file)), cancellationToken);
                string answer = await sent.Content.ReadAsStringAsync(cancellationToken);
                if (!sent.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Grafana refused {file.Title}: {(int)sent.StatusCode} {Said(answer)}");
                log.Detail($"Published {file.Title}");
                published++;
            }

            string summary = $"{published} of {files.Count} dashboards published at {endpoint}";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Grafana"] = endpoint, ["Dashboards"] = string.Join(", ", files.Select(file => file.Title)) });
        }
        catch (OperationCanceledException)
        {
            log.Error("Managed Grafana Dashboards was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"Managed Grafana Dashboards failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // Grafana's address and the cluster's query address, both as Azure lists them, or why either is not there yet.
    private static async Task<(string? Endpoint, string? ClusterUri, string Why)> ReadAddressesAsync(
        TokenCredential credential, DeployContext context, List<string> evidence, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

        using var grafana = await http.GetAsync($"{DeployArm.BaseUri}{DeployManagedGrafana.ResourceId(context)}?api-version={DeployManagedGrafana.ApiVersion}", cancellationToken);
        evidence.Add($"GET grafana/{DeployManagedGrafana.GrafanaName(context)} -> {(int)grafana.StatusCode}");
        string? endpoint = grafana.IsSuccessStatusCode ? DeployManagedGrafana.EndpointIn(await grafana.Content.ReadAsStringAsync(cancellationToken)) : null;
        if (endpoint is null)
            return (null, null, $"{DeployManagedGrafana.GrafanaName(context)} has no endpoint yet; deploy the Azure Managed Grafana step");

        using var cluster = await http.GetAsync($"{DeployArm.BaseUri}{DeployManifest.ArmIdFor(DeployAzureDataExplorer.StepId, context)}?api-version={ClusterApiVersion}", cancellationToken);
        evidence.Add($"GET clusters/{DeployAzureDataExplorer.ClusterName(context)} -> {(int)cluster.StatusCode}");
        string? clusterUri = cluster.IsSuccessStatusCode ? DeployAzureDataExplorer.ReadCluster(await cluster.Content.ReadAsStringAsync(cancellationToken)).QueryUri : null;
        return string.IsNullOrEmpty(clusterUri)
            ? (endpoint, null, $"{DeployAzureDataExplorer.ClusterName(context)} lists no query address; deploy the Azure Data Explorer step")
            : (endpoint, clusterUri, string.Empty);
    }

    private const int SignInAttempts = 10;
    private static readonly TimeSpan SignInWait = TimeSpan.FromSeconds(30);

    // A Grafana role granted a moment ago takes minutes to reach Grafana, which refuses the sign-in until then, so a fresh instance is asked
    // again rather than failed on the first run.
    private static async Task<HttpClient> SignedInGrafanaAsync(TokenCredential credential, string endpoint, IDeployStepLog log, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            var client = await GrafanaClientAsync(credential, endpoint, cancellationToken);
            using var me = await client.GetAsync("api/user", cancellationToken);
            if (me.IsSuccessStatusCode)
                return client;
            client.Dispose();
            bool notYet = me.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
            if (!notYet || attempt == SignInAttempts)
                throw new InvalidOperationException(notYet
                    ? $"Grafana still refused your sign-in after {SignInAttempts} tries over {(SignInAttempts - 1) * SignInWait.TotalMinutes:0.#} minutes, {(int)me.StatusCode}; check Role Assignment You Managed Grafana"
                    : $"Grafana refused your sign-in: {(int)me.StatusCode} {Said(await me.Content.ReadAsStringAsync(cancellationToken))}");
            log.Detail($"Grafana has not accepted your sign-in yet, {(int)me.StatusCode}; asking again in {SignInWait.TotalSeconds:0} seconds");
            await Task.Delay(SignInWait, cancellationToken);
        }
    }

    // Grafana's gateway answers a refusal with a styled page; the page says nothing a log can use.
    private static string Said(string body) => body.TrimStart().StartsWith('<') ? "with a sign-in page" : DeployArm.Trim(body);

    private static async Task<HttpClient> GrafanaClientAsync(TokenCredential credential, string endpoint, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext([GrafanaDashboardFiles.Scope]), cancellationToken);
        var client = new HttpClient { BaseAddress = new Uri(endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return client;
    }

    // Created when absent and replaced when present, so the cluster and database always match what this deploy declares.
    private static async Task PutDataSourceAsync(HttpClient grafana, string clusterUri, string database, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var body = GrafanaDashboardFiles.DataSourceBody(clusterUri, database);
        using var existing = await grafana.GetAsync($"api/datasources/uid/{GrafanaDashboardFiles.DataSourceUid}", cancellationToken);
        using var sent = existing.StatusCode == HttpStatusCode.NotFound
            ? await grafana.PostAsync("api/datasources", Json(body), cancellationToken)
            : await grafana.PutAsync($"api/datasources/uid/{GrafanaDashboardFiles.DataSourceUid}", Json(body), cancellationToken);
        string answer = await sent.Content.ReadAsStringAsync(cancellationToken);
        if (!sent.IsSuccessStatusCode)
            throw new InvalidOperationException($"Grafana refused the Data Explorer data source: {(int)sent.StatusCode} {Said(answer)}");
        log.Detail($"Data Explorer data source reads {database} at {clusterUri}");
    }

    private static StringContent Json(JsonObject body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}
