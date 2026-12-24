using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// The API Management gateway, with the system-assigned identity it calls the function app as; its API and MCP server are DeployApiManagementMcpServer's.
// Developer is the cheapest tier that carries API Management's MCP server features; Consumption does not.
public sealed class DeployAzureApiManagement : IDeployStep
{
    public const string StepId = "azure-api-management";
    private const string TemplateResource = "eve.Deploy.azure-api-management.json";
    public const string ApiVersion = "2024-05-01";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAzureApiManagement(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? DeployResultKey => "apiManagementGateway";

    public string? ExpectedName(DeployContext context) => ServiceName(context);

    public static string ServiceName(DeployContext context) => $"{context.ParentPrefix}{AzureResourceCodes.ApiManagement}";

    public static string GatewayUrl(DeployContext context) => $"https://{ServiceName(context)}.azure-api.net";

    public static string ServiceResourceId(DeployContext context) => DeployManifest.ArmIdFor(StepId, context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

            var evidence = new List<string>();
            string serviceUri = $"{DeployArm.BaseUri}{ServiceResourceId(context)}?api-version={ApiVersion}";
            using var response = await http.GetAsync(serviceUri, cancellationToken);
            evidence.Add($"GET {serviceUri} -> {(int)response.StatusCode}");

            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(ServiceName(context)).Showing([.. evidence]);

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{ServiceName(context)} could not be read: {(int)response.StatusCode}").Showing([.. evidence]);

            var settings = DeployManifest.SettingsFor(StepId, context);
            var observed = DeployAzureDataExplorer.ObserveCluster(body, settings);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);
            evidence.AddRange(PermanentResourceCheck.Explain(observed, settings));

            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                return DeployStepPresence.Differs($"{ServiceName(context)}: {verdict.Describe()}").Showing([.. evidence]);

            // A gateway still being created reads as present but cannot be used, so the row says so rather than Exists.
            string? state = ReadProvisioningState(body);
            evidence.Add($"provisioning state {state ?? "absent"}");
            if (!string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase))
                return DeployStepPresence.Differs($"{ServiceName(context)} is {state ?? "in an unknown state"}").Showing([.. evidence]);

            return DeployStepPresence.Exists(GatewayUrl(context)).Showing([.. evidence]);
        });

    public static string? ReadProvisioningState(string body)
    {
        using var document = JsonDocument.Parse(body);
        return PermanentResourceCheck.ReadPath(document.RootElement, "properties.provisioningState");
    }

    public static Dictionary<string, string> TemplateParameters(DeployContext context) => new()
    {
        ["serviceName"] = ServiceName(context),
        ["location"] = context.Location,
        ["publisherEmail"] = context.PublisherEmail ?? throw new InvalidOperationException("API Management needs an owner's address: set apiManagementPublisherEmail in appsettings.local.json, or sign in first."),
        ["publisherName"] = context.PublisherName ?? "eve"
    };

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            // A shared gateway is prod's, billed by the hour whether used or not; a test instance writes only its own APIs under it.
            if (context.SharesParents)
            {
                log.Detail($"{ServiceName(context)} is shared from {context.ParentPrefix} and left as it is");
                return DeployStepResult.Ok($"{GatewayUrl(context)} is shared", Outputs(context));
            }

            // A new API Management service takes far longer to create than anything else in the deployment, so this row waits longest.
            log.Detail($"A new {ServiceName(context)} takes 30 to 40 minutes to create and activate; a run that finds it already there is quick.");
            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(context));
            await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, ServiceName(context), body, TimeSpan.FromMinutes(90), log, cancellationToken);

            string summary = $"{GatewayUrl(context)} is ready";
            log.Success(summary);
            return DeployStepResult.Ok(summary, Outputs(context));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{ServiceName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{ServiceName(context)} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    private static Dictionary<string, string> Outputs(DeployContext context) => new()
    {
        ["Name"] = ServiceName(context),
        ["Gateway"] = GatewayUrl(context),
        ["Tier"] = "Developer"
    };
}
