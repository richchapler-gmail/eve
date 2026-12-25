using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;

namespace maas.Deploy;

// Eve Jobs on the gateway, from azure-api-management-job-server.bicep: written when it changed and left alone when it did not, as the chats' server is.
// decision-the-factory-schedules-and-anything-with-a-model-goes-through-mcp
public sealed class DeployApiManagementJobServer : IDeployStep
{
    public const string StepId = "api-management-job-server";
    private const string TemplateResource = "eve.Deploy.azure-api-management-job-server.json";
    private const string ExistsParameter = "jobServerExists";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployApiManagementJobServer(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the gateway's note of what was last published, and whether the server exists";

    public string? DeployResultKey => "jobServerEndpoint";

    public string? ExpectedName(DeployContext context) => JobServer.Name(context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PublishedName(DeployContext context) => $"{context.PermanentPrefix}-jobs-published";

    public static Dictionary<string, string> TemplateParameters(DeployContext context, string functionAppHost, string clientId, string factoryPrincipalId) => new()
    {
        ["serviceName"] = DeployAzureApiManagement.ServiceName(context),
        ["namePrefix"] = context.PermanentPrefix,
        ["functionAppHost"] = functionAppHost,
        ["jobServerPolicy"] = JobServer.ServerPolicy(context, clientId, factoryPrincipalId),
        ["jobApiPolicy"] = JobServer.ApiPolicy(context, clientId, factoryPrincipalId)
    };

    private static string Published(IReadOnlyDictionary<string, string> parameters)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ArmTemplateDeployment.ReadEmbedded(TemplateResource) + "\n"
            + string.Join("\n", parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value)))))[..32].ToLowerInvariant();

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            var evidence = new List<string>();

            async Task<(HttpStatusCode Status, string Body)> GetAsync(string path, string apiVersion, string more = "")
            {
                string uri = DeployApiManagementMcpServer.ApisUri(context, path, apiVersion) + more;
                using var response = await http.GetAsync(uri, cancellationToken);
                evidence.Add($"GET {uri} -> {(int)response.StatusCode}");
                return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
            }

            string name = JobServer.Name(context);
            var server = await GetAsync(name, DeployApiManagementMcpServer.McpApiVersion);
            if (server.Status == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(name).Showing([.. evidence]);
            if (server.Status != HttpStatusCode.OK)
                return DeployStepPresence.Unknown($"{name} could not be read: {(int)server.Status}").Showing([.. evidence]);

            foreach (string function in JobServer.Tools)
                if ((await GetAsync($"{name}/tools/{JobServer.ToolName(context, function)}", DeployApiManagementMcpServer.McpApiVersion)).Status != HttpStatusCode.OK)
                    return DeployStepPresence.Differs($"{name} has no {function} tool").Showing([.. evidence]);

            string? factory = (await DataFactoryIdentity.ReadAsync(credential, context, cancellationToken)).PrincipalId;
            foreach (var (api, version) in new[] { (name, DeployApiManagementMcpServer.McpApiVersion), (JobServer.ApiName(context), DeployAzureApiManagement.ApiVersion) })
            {
                var policy = await GetAsync($"{api}/policies/policy", version, "&format=rawxml");
                if (policy.Status != HttpStatusCode.OK || !JobServer.PolicyAdmitsOnlyTheFactory(policy.Body, factory))
                    return DeployStepPresence.Differs($"{api} does not admit this instance's factory alone").Showing([.. evidence]);
            }

            return DeployStepPresence.Exists(name).Showing([.. evidence]);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        string name = JobServer.Name(context);

        // As the chats' server is: a try never writes on the shared gateway. decision-main-writes-every-copys-front-door
        if (!context.WritesFrontDoor)
        {
            string left = $"{name} is left as main last wrote it; main's deploy writes it on the copy before the live eve's";
            log.Detail(left);
            return DeployStepResult.Skipped(left);
        }

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            string host = await DeployDataFactoryPipelines.ResolveFunctionAppHostAsync(http, context, log, cancellationToken);
            string clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken))
                ?? throw new InvalidOperationException($"No application registration named {context.ApplicationRegistrationName} was found, so {name} has no audience to check a token for. Deploy the Azure Application Registration step.");
            var identity = await DataFactoryIdentity.ReadAsync(credential, context, cancellationToken, directoryAttempts: 3);
            string factory = identity.PrincipalId ?? throw new InvalidOperationException($"The factory's identity could not be read, so {name} has nobody it may admit: {identity.Detail}");

            var parameters = TemplateParameters(context, host, clientId, factory);
            string published = Published(parameters);
            string? last = await DeployApiManagementMcpServer.ReadNamedValueAsync(http, context, PublishedName(context), cancellationToken);
            if (last == published)
                log.Detail($"{name} is as last published ({published}), so it is left alone");
            else
                await DeployApiManagementMcpServer.WriteBetweenNotesAsync(note => DeployApiManagementMcpServer.WriteNamedValueAsync(http, context, PublishedName(context), note, cancellationToken), published, async () =>
                {
                    using (var server = await http.GetAsync(DeployApiManagementMcpServer.ApisUri(context, name, DeployApiManagementMcpServer.McpApiVersion), cancellationToken))
                        parameters[ExistsParameter] = server.StatusCode == HttpStatusCode.OK ? "true" : "false";
                    await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, $"{DeployAzureApiManagement.ServiceName(context)}-job-server",
                        ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), parameters), TimeSpan.FromMinutes(15), log, cancellationToken);
                });

            string summary = $"{JobServer.Endpoint(context)} offers {string.Join(", ", JobServer.Tools)} to {context.DataFactoryName}'s identity alone";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string>
            {
                ["Name"] = name,
                ["Endpoint"] = JobServer.Endpoint(context),
                ["Tools"] = string.Join(", ", JobServer.Tools),
                ["Admits"] = $"{context.DataFactoryName}, object id {factory}",
                ["Published"] = published
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
