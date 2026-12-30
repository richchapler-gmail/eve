using System;
using System.Collections.Generic;
using System.Linq;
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

    public const string RoleAssignmentApiVersion = "2022-04-01";

    // Role definitions are read with the same api-version the assignments are written with, because
    // they are the same provider and the same generation of that API.
    private const string RoleDefinitionApiVersion = "2022-04-01";

    // Null but in a drill, which plays an old failure back at a real row: a scripted Azure behind its client and a clock that skips the waiting.
    // decision-a-safety-net-is-done-when-its-drill-passes
    internal static readonly AsyncLocal<(HttpMessageHandler Azure, TimeProvider Clock)?> Drill = new();

    public static HttpClient CreateClient(string token, TimeSpan timeout)
    {
        var http = Drill.Value is { } drill ? new HttpClient(drill.Azure, disposeHandler: false) : new HttpClient();
        http.Timeout = timeout;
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

    // Every item of a list, page after page, or null and why when any page could not be read; a group not made yet holds nothing.
    public static async Task<(IReadOnlyList<JsonElement>? Items, string Said)> ListAsync(HttpClient http, string path, CancellationToken cancellationToken)
    {
        var items = new List<JsonElement>();
        string? next = $"{BaseUri}{path}";
        while (next is not null)
        {
            // The client carries the sign-in, so a page is asked of Azure Resource Manager and nobody else.
            if (!next.StartsWith($"{BaseUri}/", StringComparison.OrdinalIgnoreCase))
                return (null, "a further page is not Azure Resource Manager's");
            using var response = await http.GetAsync(next, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound && body.Contains("ResourceGroupNotFound", StringComparison.Ordinal))
                return ([], "no such group");
            if (!response.IsSuccessStatusCode)
                return (null, $"{(int)response.StatusCode}");
            using var document = JsonDocument.Parse(body);
            items.AddRange(document.RootElement.GetProperty("value").EnumerateArray().Select(item => item.Clone()));
            next = document.RootElement.TryGetProperty("nextLink", out var link) && link.GetString() is { Length: > 0 } further ? further : null;
        }
        return (items, $"{items.Count} listed");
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

    // The ids of the listed assignments of this role at this exact scope, since a list at a scope also carries what is inherited from above it.
    public static IReadOnlyList<string> AssignmentIds(string body, string scope, string roleId)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("value").EnumerateArray()
            .Where(assignment => assignment.GetProperty("properties") is var properties
                && string.Equals(properties.GetProperty("scope").GetString()?.TrimEnd('/'), scope.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                && properties.GetProperty("roleDefinitionId").GetString()?.EndsWith($"/{roleId}", StringComparison.OrdinalIgnoreCase) == true)
            .Select(assignment => assignment.GetProperty("id").GetString()!)
            .ToArray();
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

        // From the Bicep file for the scope's type; one held under another assignment's name, granted in the portal or by another tool, reads as held.
        return await RoleAssignmentTemplate.DeployAsync(http, subscriptionId, scope, principalId, roleId, principalType, cancellationToken);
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
