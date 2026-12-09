using System;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;


namespace maas.Deploy;

// The factory's system-assigned identity, read for the rows that grant to it and the Call Handler that admits it.
// Kusto is granted by object id, while the function app's allow-list matches the token's appid or azp, so both ids are read.
public static class DataFactoryIdentity
{
    public enum State
    {
        Held,
        NoIdentity,
        Absent,
        Unreadable
    }

    public readonly record struct Read(State State, string? PrincipalId, string? ApplicationId, string Detail);

    // A fresh identity can take a minute to reach the directory, so a run asks more than once; a probe asks once.
    private static readonly TimeSpan DirectoryRetryDelay = TimeSpan.FromSeconds(10);

    public static async Task<Read> ReadAsync(
        TokenCredential credential,
        DeployContext context,
        CancellationToken cancellationToken,
        int directoryAttempts = 1)
    {
        string factoryId = DeployManifest.ArmIdFor(DeployAzureDataFactory.StepId, context);
        string uri = $"{DeployArm.BaseUri}{factoryId}?api-version={DeployDataFactoryPipelines.ApiVersion}";
        string where = $"GET factories/{context.DataFactoryName}";

        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        using var response = await http.GetAsync(uri, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return new Read(State.Absent, null, null, $"{where} -> 404");

        if (!response.IsSuccessStatusCode)
            return new Read(State.Unreadable, null, null, $"{where} -> {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        string? principalId = PrincipalIdIn(body);

        if (string.IsNullOrWhiteSpace(principalId))
            return new Read(State.NoIdentity, null, null, $"{where} -> 200, no system-assigned identity");

        string? applicationId = null;
        string directory = "not asked";

        for (int attempt = 1; attempt <= Math.Max(1, directoryAttempts); attempt++)
        {
            try
            {
                applicationId = await DeployAzureApplicationRegistration.ResolveServicePrincipalApplicationIdAsync(credential, principalId, cancellationToken);
                directory = applicationId is null ? "the directory returned no appId" : $"appId {applicationId}";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                directory = $"the directory did not answer ({ex.Message.Split('\n')[0].Trim()})";
            }

            if (applicationId is not null || attempt == directoryAttempts)
                break;

            await Task.Delay(DirectoryRetryDelay, cancellationToken);
        }

        return applicationId is null
            ? new Read(State.Unreadable, principalId, null, $"{where} -> 200, principalId {principalId}; {directory}")
            : new Read(State.Held, principalId, applicationId, $"{where} -> 200, principalId {principalId}, {directory}");
    }

    // The object id of the system-assigned identity on a factory body, or null when it has none.
    public static string? PrincipalIdIn(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement.TryGetProperty("identity", out var identity)
                && identity.ValueKind == JsonValueKind.Object
                && identity.TryGetProperty("principalId", out var principal)
                && principal.ValueKind == JsonValueKind.String
                    ? principal.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
