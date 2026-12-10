using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.ResourceManager;

namespace maas.Deploy;

// Azure Managed Grafana, where eve's dashboards live as files Deploy All publishes.
// eve-documentation/DECISIONS.md#decision-dashboards-are-grafana-files-deploy-all-publishes
public sealed class DeployManagedGrafana : IDeployStep
{
    public const string StepId = "azure-managed-grafana";
    public const string ApiVersion = "2025-08-01";

    private const string TemplateResource = "eve.Deploy.azure-managed-grafana.json";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployManagedGrafana(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? DeployResultKey => "managedGrafana";

    public string? ExpectedName(DeployContext context) => GrafanaName(context);

    public static string GrafanaName(DeployContext context) => $"{context.PermanentPrefix}grafana";

    public static string ResourceId(DeployContext context) => DeployManifest.ArmIdFor(StepId, context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            var evidence = new List<string>();

            string uri = $"{DeployArm.BaseUri}{ResourceId(context)}?api-version={ApiVersion}";
            using var response = await http.GetAsync(uri, cancellationToken);
            evidence.Add($"GET {uri} -> {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(GrafanaName(context)).Showing([.. evidence]);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{GrafanaName(context)} could not be read: {(int)response.StatusCode}").Showing([.. evidence]);

            var settings = DeployManifest.SettingsFor(StepId, context);
            var observed = DeployAzureDataExplorer.ObserveCluster(body, settings);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);
            evidence.AddRange(PermanentResourceCheck.Explain(observed, settings));
            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                return DeployStepPresence.Differs($"{GrafanaName(context)}: {verdict.Describe()}").Showing([.. evidence]);

            if (!HoldsPlugin(body, GrafanaStyle.EChartsPanel))
                return DeployStepPresence.Differs($"{GrafanaName(context)} lacks the {GrafanaStyle.EChartsPanel} plugin the house style draws with").Showing([.. evidence]);

            return DeployStepPresence.Exists($"{GrafanaName(context)} at {EndpointIn(body) ?? "an endpoint not yet listed"}").Showing([.. evidence]);
        });

    // The instance's address, which Azure assigns, as its resource lists it.
    public static string? EndpointIn(string body)
    {
        using var document = System.Text.Json.JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("properties", out var properties)
            && properties.TryGetProperty("endpoint", out var endpoint)
            && endpoint.GetString() is { Length: > 0 } address
                ? address.TrimEnd('/')
                : null;
    }

    // Whether the instance lists a plugin among those it installed.
    public static bool HoldsPlugin(string body, string pluginId)
    {
        using var document = System.Text.Json.JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("properties", out var properties)
            && properties.TryGetProperty("grafanaPlugins", out var plugins)
            && plugins.ValueKind == System.Text.Json.JsonValueKind.Object
            && plugins.TryGetProperty(pluginId, out _);
    }

    public static Dictionary<string, string> TemplateParameters(DeployContext context) => new()
    {
        ["grafanaName"] = GrafanaName(context),
        ["location"] = context.Location
    };

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var subscription = await new ArmClient(credential, context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
            await DeployResourceProvider.EnsureRegisteredAsync(subscription, DeployResourceProvider.Dashboard, log, cancellationToken);

            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(context));
            await ArmTemplateDeployment.DeployAsync(http, context, GrafanaName(context), body, TimeSpan.FromMinutes(20), log, cancellationToken);

            string summary = $"{GrafanaName(context)} is ready";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Name"] = GrafanaName(context) });
        }
        catch (OperationCanceledException)
        {
            log.Error($"{GrafanaName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"{GrafanaName(context)} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }
}
