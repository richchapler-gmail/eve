using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// MCP tool: add_user makes one Entra account at the tenant's default domain and puts it in Eve Users, as the function app's own identity,
// which holds User Administrator in Entra by the owner's one grant. eve-documentation/DECISIONS.md#decision-eve-adds-people-as-her-own-identity
public sealed class AddUser
{
    public const string FunctionName = "add_user";
    public const string NameField = "name";
    public const string DisplayNameField = "displayName";
    public const string GroupSuffix = "users";
    public const string FunctionAppSuffix = "func";
    public const string NotGranted = "eve may not add people yet: in the Entra admin center, give the function app's identity the User Administrator role, once";

    private const string GraphBaseUri = "https://graph.microsoft.com/v1.0";
    private static readonly Regex NamePattern = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.Compiled);

    private readonly Func<CancellationToken, Task<string>> _token;
    private readonly HttpClient _http;
    private readonly string? _siteName;

    public AddUser(Func<CancellationToken, Task<string>> token, HttpClient http, string? siteName)
    {
        _token = token;
        _http = http;
        _siteName = siteName;
    }

    // The account's name before the @, lowercase, as Entra takes a mail nickname; null when it cannot be one.
    public static string? AccountName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim().ToLowerInvariant();
        return NamePattern.IsMatch(trimmed) ? trimmed : null;
    }

    // Eve Users is named for the instance, as the function app is: evefunc's group is eveusers.
    public static string? GroupName(string? siteName)
        => siteName is { Length: > 0 } && siteName.EndsWith(FunctionAppSuffix, StringComparison.OrdinalIgnoreCase) && siteName.Length > FunctionAppSuffix.Length
            ? siteName[..^FunctionAppSuffix.Length].ToLowerInvariant() + GroupSuffix
            : null;

    // Shown once and changed at first sign-in, so it is never kept; four kinds of character, as Entra's password rule asks.
    public static string OneTimePassword()
    {
        const string letters = "abcdefghijkmnpqrstuvwxyz";
        const string capitals = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "23456789";
        const string marks = "!#$%*+-=?@";
        var text = new StringBuilder();
        foreach (string set in new[] { capitals, letters, letters, letters, digits, marks, letters, letters, digits, capitals, letters, digits, marks, letters, letters, digits })
            text.Append(set[RandomNumberGenerator.GetInt32(set.Length)]);
        return text.ToString();
    }

    public static JsonObject UserBody(string accountName, string displayName, string domain, string password)
        => new()
        {
            ["accountEnabled"] = true,
            ["displayName"] = displayName,
            ["mailNickname"] = accountName,
            ["userPrincipalName"] = $"{accountName}@{domain}",
            ["passwordProfile"] = new JsonObject { ["forceChangePasswordNextSignIn"] = true, ["password"] = password }
        };

    // The tenant's default domain from GET organization, where a new account's address is made.
    public static string? DefaultDomain(JsonElement organization)
    {
        if (!organization.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var org in value.EnumerateArray())
            if (org.TryGetProperty("verifiedDomains", out var domains) && domains.ValueKind == JsonValueKind.Array)
                foreach (var domain in domains.EnumerateArray())
                    if (domain.TryGetProperty("isDefault", out var isDefault) && isDefault.ValueKind == JsonValueKind.True
                        && domain.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } found)
                        return found;
        return null;
    }

    public static string? FirstId(JsonElement page)
        => page.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null).FirstOrDefault(id => id is { Length: > 0 })
            : null;

    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? accountName = AccountName(body[NameField]?.GetValue<string>());
        if (accountName is null)
            throw new ArgumentException($"{NameField} is the account's name before the @: lowercase letters, digits, dots, hyphens or underscores, at most 64.");
        string displayName = body[DisplayNameField]?.GetValue<string>()?.Trim() is { Length: > 0 } given ? given : accountName;
        string group = GroupName(_siteName) ?? throw new InvalidOperationException("The function app's name does not end in func, so Eve Users cannot be named.");

        string token = await _token(cancellationToken);
        using var organization = await GraphAsync(HttpMethod.Get, "organization?$select=verifiedDomains", token, null, cancellationToken);
        string domain = DefaultDomain(organization.RootElement) ?? throw new InvalidOperationException("Entra answered no default domain.");

        string filter = Uri.EscapeDataString($"displayName eq '{group}'");
        using var groups = await GraphAsync(HttpMethod.Get, $"groups?$filter={filter}&$select=id", token, null, cancellationToken);
        string groupId = FirstId(groups.RootElement) ?? throw new InvalidOperationException($"No group named {group}; run Deploy All's Eve Users row.");

        string password = OneTimePassword();
        using var made = await GraphAsync(HttpMethod.Post, "users", token, UserBody(accountName, displayName, domain, password), cancellationToken);
        string userId = made.RootElement.GetProperty("id").GetString()!;

        using var _ = await GraphAsync(HttpMethod.Post, $"groups/{groupId}/members/$ref", token,
            new JsonObject { ["@odata.id"] = $"{GraphBaseUri}/directoryObjects/{userId}" }, cancellationToken);

        return new JsonObject
        {
            ["userPrincipalName"] = $"{accountName}@{domain}",
            ["displayName"] = displayName,
            ["group"] = group,
            ["oneTimePassword"] = password,
            ["note"] = "Shown once and not kept: the person changes it at first sign-in."
        };
    }

    private async Task<JsonDocument> GraphAsync(HttpMethod method, string path, string token, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, $"{GraphBaseUri}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        string payload = await response.Content.ReadAsStringAsync(cancellationToken);

        if ((int)response.StatusCode == 403)
            throw new InvalidOperationException(NotGranted);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Microsoft Graph {method} {path.Split('?')[0]} answered {(int)response.StatusCode}: {payload[..Math.Min(payload.Length, 300)]}");

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(payload) ? "{}" : payload);
    }
}
