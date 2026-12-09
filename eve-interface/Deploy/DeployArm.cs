using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// The one place the deploy engine talks to ARM over raw HTTP, for what ArmClient has no surface for.
// The credential half lives in DeployArmCredential because eve-tests is net8.0 with no Azure SDK; callers still decide what a response means.
internal static class DeployArm
{
    public const string BaseUri = "https://management.azure.com";

    public const string Scope = "https://management.azure.com/.default";

    private const string RoleAssignmentApiVersion = "2022-04-01";

    // Role definitions are read with the same api-version the assignments are written with, because
    // they are the same provider and the same generation of that API.
    private const string RoleDefinitionApiVersion = "2022-04-01";

    public static HttpClient CreateClient(string token, TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    // Returns the GUID that names a built-in role, or null when the subscription does not publish a role by that name.
    // Looked up by name because the GUID is a tenant detail and role names have been renamed before.
    public static async Task<string?> ResolveRoleDefinitionIdAsync(
        HttpClient http,
        string subscriptionId,
        string roleName,
        CancellationToken cancellationToken)
    {
        string filter = Uri.EscapeDataString($"roleName eq '{roleName}'");
        string uri =
            $"{BaseUri}/subscriptions/{subscriptionId}/providers/Microsoft.Authorization/roleDefinitions" +
            $"?$filter={filter}&api-version={RoleDefinitionApiVersion}";

        using var response = await http.GetAsync(uri, cancellationToken);

        if (!response.IsSuccessStatusCode)
            return null;

        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        try
        {
            using var document = JsonDocument.Parse(body);

            if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var item in value.EnumerateArray())
            {
                // "name" is the GUID; "id" is the full resource path that contains it.
                if (item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                {
                    string? id = name.GetString();

                    if (!string.IsNullOrWhiteSpace(id))
                        return id;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    // Named from what it grants, so re-running a step reuses the assignment rather than stacking a new one.
    // principalType defaults to ServicePrincipal because Entra rejects a user declared as one.
    public static async Task<HttpResponseMessage> PutRoleAssignmentAsync(
        HttpClient http,
        string subscriptionId,
        string scope,
        string principalId,
        string roleId,
        CancellationToken cancellationToken,
        string principalType = "ServicePrincipal")
    {
        string roleDefinitionId = $"/subscriptions/{subscriptionId}/providers/Microsoft.Authorization/roleDefinitions/{roleId}";
        string assignmentName = DeterministicGuid($"{scope}|{principalId}|{roleId}");
        string uri = $"{BaseUri}{scope}/providers/Microsoft.Authorization/roleAssignments/{assignmentName}?api-version={RoleAssignmentApiVersion}";

        string payload = JsonSerializer.Serialize(new
        {
            properties = new
            {
                roleDefinitionId,
                principalId,
                principalType
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Put, uri)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

        return await http.SendAsync(request, cancellationToken);
    }

    // Lists assignments at the scope by principal, so a role granted by any other tool counts and not only one carrying our deterministic name.
    // Returns the response so the caller can tell a 404 from a refusal.
    public static async Task<HttpResponseMessage> GetRoleAssignmentsAsync(
        HttpClient http,
        string scope,
        string principalId,
        CancellationToken cancellationToken)
    {
        string filter = Uri.EscapeDataString($"principalId eq '{principalId}'");
        string uri = $"{BaseUri}{scope}/providers/Microsoft.Authorization/roleAssignments?api-version={RoleAssignmentApiVersion}&$filter={filter}";

        return await http.GetAsync(uri, cancellationToken);
    }

    // Whether the listed assignments include this role at this exact scope.
    // Returns null when the body cannot be read, so an unparseable answer stays distinguishable from an answer of no.
    public static bool? HoldsRole(string body, string scope, string roleId)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var assignment in value.EnumerateArray())
            {
                if (!assignment.TryGetProperty("properties", out var properties))
                    continue;

                string? assignedScope = properties.TryGetProperty("scope", out var s) ? s.GetString() : null;
                string? roleDefinitionId = properties.TryGetProperty("roleDefinitionId", out var r) ? r.GetString() : null;

                if (assignedScope == null || roleDefinitionId == null)
                    continue;

                if (!string.Equals(assignedScope.TrimEnd('/'), scope.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (roleDefinitionId.EndsWith($"/{roleId}", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
        catch
        {
            return null;
        }
    }

    // Grants only when the principal does not already hold the role, and says which happened, because a re-PUT answers 201 either way.
    // An unreadable list grants and waits, since a redundant grant costs less than a skipped one that was needed.
    public static async Task<RoleGrant> EnsureRoleAssignmentAsync(
        HttpClient http,
        string subscriptionId,
        string scope,
        string principalId,
        string roleId,
        CancellationToken cancellationToken,
        string principalType = "ServicePrincipal")
    {
        try
        {
            using var existing = await GetRoleAssignmentsAsync(http, scope, principalId, cancellationToken);

            if (existing.IsSuccessStatusCode &&
                HoldsRole(await existing.Content.ReadAsStringAsync(cancellationToken), scope, roleId) == true)
            {
                return new RoleGrant(RoleGrantOutcome.AlreadyHeld, string.Empty);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Falls through to the grant. See the note above about which way to be wrong.
        }

        using var response = await PutRoleAssignmentAsync(
            http, subscriptionId, scope, principalId, roleId, cancellationToken, principalType);

        if (response.IsSuccessStatusCode)
            return new RoleGrant(RoleGrantOutcome.Granted, string.Empty);

        // Reached when the role is held under a DIFFERENT assignment name - granted in the portal,
        // by a policy, or by another tool. Nothing was created, so nothing needs to propagate.
        if (response.StatusCode == HttpStatusCode.Conflict)
            return new RoleGrant(RoleGrantOutcome.AlreadyHeld, string.Empty);

        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        return new RoleGrant(
            RoleGrantOutcome.Refused,
            $"{(int)response.StatusCode} {response.ReasonPhrase}: {Trim(body)}");
    }

    public static string DeterministicGuid(string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return new Guid(hash.AsSpan(0, 16)).ToString();
    }

    // ARM error bodies are multi-line JSON. A step log is one line per message, so only enough of
    // it survives to name the failure.
    public static string Trim(string body)
    {
        string single = body.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length > 300 ? single[..300] + "..." : single;
    }
}

// What EnsureRoleAssignmentAsync did, which is not the same question as whether it worked.
// Granted is the only outcome that needs a propagation wait.
public enum RoleGrantOutcome
{
    AlreadyHeld,
    Granted,
    Refused
}

public sealed record RoleGrant(RoleGrantOutcome Outcome, string Reason)
{
    public bool Ok => Outcome != RoleGrantOutcome.Refused;

    // Only a new assignment has to propagate. Asked as a property so no caller has to remember
    // which of the three outcomes means "wait".
    public bool NeedsPropagation => Outcome == RoleGrantOutcome.Granted;
}
