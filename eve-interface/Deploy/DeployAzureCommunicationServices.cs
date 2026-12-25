using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.ResourceManager;
using maas.Diagnostics;


namespace maas.Deploy;

// Where the function app sends a report's email and the address it comes from.
public sealed record EmailSender(string Endpoint, string Address);

// What emails the owner each job's report. Nothing waits on this row, so mail that cannot be set up never holds back a deploy.
// decision-each-jobs-report-is-emailed-from-the-one-clock
public sealed class DeployAzureCommunicationServices : IDeployStep
{
    public const string StepId = "azure-communication-services";
    public const string Template = "eve.Deploy.azure-communication-services.json";
    public const string ApiVersion = "2025-05-01";
    public const string DataLocation = "United States";

    // Both named by Microsoft for a domain it provides, and the only sender there is on one.
    public const string DomainName = "AzureManagedDomain";
    public const string SenderName = "DoNotReply";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAzureCommunicationServices(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => context.CommunicationServiceName;

    public static string ResourceId(DeployContext context) => DeployManifest.ArmIdFor(StepId, context);

    public static string DomainResourceId(DeployContext context)
        => $"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}/providers/Microsoft.Communication/emailServices/{context.EmailServiceName}/domains/{DomainName}";

    public static Dictionary<string, string> TemplateParameters(DeployContext context) => new()
    {
        ["communicationServiceName"] = context.CommunicationServiceName,
        ["emailServiceName"] = context.EmailServiceName,
        ["dataLocation"] = DataLocation
    };

    // The endpoint and the sender out of ARM's two answers, or null while either has not finished being made.
    public static EmailSender? Read(string communicationService, string domain)
    {
        static string? Property(string body, string name) => JsonNode.Parse(body)?["properties"]?[name] is JsonValue value && value.TryGetValue(out string? text) && text.Length > 0 ? text : null;
        return Property(communicationService, "hostName") is { } host && Property(domain, "mailFromSenderDomain") is { } sender
            ? new EmailSender($"https://{host}", $"{SenderName}@{sender}") : null;
    }

    // Null when it is not made; any other refusal is thrown, so its caller says what Azure answered.
    public static async Task<EmailSender?> ReadAsync(TokenCredential credential, DeployContext context, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        var bodies = new List<string>();
        foreach (string id in new[] { ResourceId(context), DomainResourceId(context) })
        {
            using var response = await http.GetAsync($"{DeployArm.BaseUri}{id}?api-version={ApiVersion}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{id.Split('/')[^1]} answered {(int)response.StatusCode}: {DeployArm.Trim(body)}");
            bodies.Add(body);
        }
        return Read(bodies[0], bodies[1]);
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            return await ReadAsync(_credentialFactory(context.TenantId), context, cancellationToken) is { } email
                ? DeployStepPresence.Exists(context.CommunicationServiceName).Showing($"sends as {email.Address} through {email.Endpoint}")
                : DeployStepPresence.Missing(context.CommunicationServiceName);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var subscription = await new ArmClient(credential, context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
            if (!await DeployResourceProvider.IsRegisteredAsync(subscription, DeployResourceProvider.Communication, cancellationToken))
            {
                string waits = $"{DeployResourceProvider.Communication} is not registered on the subscription yet; the GitHub Deploy Resource Group row registers it on the owner's device, and the next deploy makes this";
                log.Detail(waits);
                return DeployStepResult.Skipped(waits);
            }

            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
            await ArmTemplateDeployment.DeployAsync(http, context, context.CommunicationServiceName, ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(Template), TemplateParameters(context)),
                TimeSpan.FromMinutes(10), log, cancellationToken);

            if (await ReadAsync(credential, context, cancellationToken) is not { } email)
            {
                string unread = $"{context.CommunicationServiceName} was made and gives no sender address yet; run this row again";
                log.Error(unread);
                return DeployStepResult.Failed(unread);
            }

            log.Success($"{context.CommunicationServiceName} sends as {email.Address}");
            return DeployStepResult.Ok(context.CommunicationServiceName, new Dictionary<string, string> { ["Endpoint"] = email.Endpoint, ["Sender"] = email.Address });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{context.CommunicationServiceName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{context.CommunicationServiceName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
