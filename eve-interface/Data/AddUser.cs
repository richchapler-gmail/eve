using System;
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

// MCP tool: add_user makes one Entra account at the tenant's default domain and puts it in Eve Users, as the function app's own identity, which may
// make an account and change that one group, and may read nothing in the directory. decision-eve-adds-people-as-her-own-identity
public sealed class AddUser
{
    public const string FunctionName = "add_user";
    public const string NameField = "name";
    public const string DisplayNameField = "displayName";
    public const string GroupSuffix = "users";
    public const string FunctionAppSuffix = "func";

    // Where an account says which group add_user made it for. Under User.Create it can be written only as an account is made, so nobody already in the
    // directory can be given it, and Deploy All leaves in the group whoever carries it. decision-people-add-user-made-stay-in-eve-users
    public const string MadeForField = "employeeType";
    public const string NotGranted = "eve may not add people yet: her identity needs one Microsoft Graph permission, User.Create, which only the owner can grant";
    public const string NotOwner = "eve may not change who is in Eve Users: her identity has to be made an owner of that group, which only the owner can do";
    public const string NotDeployed = "eve does not know her directory yet: the owner's device writes it beside her resource group, and her next update after that hands it to her";

    private const string GraphBaseUri = "https://graph.microsoft.com/v1.0";
    private static readonly Regex NamePattern = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.Compiled);

    private readonly Func<CancellationToken, Task<string>> _token;
    private readonly HttpClient _http;
    private readonly string? _siteName;
    private readonly string? _domain;
    private readonly string? _groupId;
    private readonly Action<string>? _log;

    // The domain and the group's id come from Deploy All's settings, since asking Entra for either would need a permission to read the directory.
    public AddUser(Func<CancellationToken, Task<string>> token, HttpClient http, string? siteName, string? domain, string? groupId, Action<string>? log = null)
    {
        _token = token;
        _http = http;
        _siteName = siteName;
        _domain = domain;
        _groupId = groupId;
        _log = log;
    }

    // The account's name before the @, lowercase, as Entra takes a mail nickname; null when it cannot be one.
    public static string? AccountName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim().ToLowerInvariant();
        return NamePattern.IsMatch(trimmed) ? trimmed : null;
    }

    // Eve Users is named for the instance, as the function app is: evefunc's group is eveusers.
    public static string? GroupName(string? siteName) => InstanceName(siteName) is { } instance ? instance + GroupSuffix : null;

    // What every name of this instance begins with, read from the function app's own.
    public static string? InstanceName(string? siteName)
        => siteName is { Length: > 0 } && siteName.EndsWith(FunctionAppSuffix, StringComparison.OrdinalIgnoreCase) && siteName.Length > FunctionAppSuffix.Length
            ? siteName[..^FunctionAppSuffix.Length].ToLowerInvariant()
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

    public static JsonObject UserBody(string accountName, string displayName, string domain, string password, string group)
        => new()
        {
            ["accountEnabled"] = true,
            ["displayName"] = displayName,
            ["mailNickname"] = accountName,
            ["userPrincipalName"] = $"{accountName}@{domain}",
            [MadeForField] = group,
            ["passwordProfile"] = new JsonObject { ["forceChangePasswordNextSignIn"] = true, ["password"] = password }
        };

    // The tenant's default domain from GET organization, read by Deploy All as the person, where a new account's address is made.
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

    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? accountName = AccountName(body[NameField]?.GetValue<string>());
        if (accountName is null)
            throw new ArgumentException($"{NameField} is the account's name before the @: lowercase letters, digits, dots, hyphens or underscores, at most 64.");
        string displayName = body[DisplayNameField]?.GetValue<string>()?.Trim() is { Length: > 0 } given ? given : accountName;
        string group = GroupName(_siteName) ?? throw new InvalidOperationException("The function app's name does not end in func, so Eve Users cannot be named.");

        if (string.IsNullOrWhiteSpace(_domain) || string.IsNullOrWhiteSpace(_groupId))
            throw new InvalidOperationException(NotDeployed);

        string token = await _token(cancellationToken);
        string password = OneTimePassword();
        using var made = await GraphAsync(HttpMethod.Post, "users", token, UserBody(accountName, displayName, _domain, password, group), NotGranted, cancellationToken);
        string userId = made.RootElement.GetProperty("id").GetString()!;

        // Once the account is made its password must reach the caller, so a group that refuses it is said beside the password, never thrown over it.
        string? refused = null;
        try
        {
            using var _ = await GraphAsync(HttpMethod.Post, $"groups/{_groupId}/members/$ref", token,
                new JsonObject { ["@odata.id"] = $"{GraphBaseUri}/directoryObjects/{userId}" }, NotOwner, cancellationToken);
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException)
        {
            refused = error.Message;
        }

        // Who let somebody in, kept in Logs by the account's id; never its password.
        string asker = body[OwnerPress.UserIdField] is JsonValue asking && asking.TryGetValue(out string? person) && !string.IsNullOrWhiteSpace(person) ? person : "eve's own identity";
        _log?.Invoke($"{FunctionName}: {asker} added the account {userId}, {(refused is null ? "in" : "not in")} {group}");

        return new JsonObject
        {
            ["userPrincipalName"] = $"{accountName}@{_domain}",
            ["displayName"] = displayName,
            ["group"] = group,
            ["inGroup"] = refused is null,
            ["oneTimePassword"] = password,
            ["note"] = "Shown once and not kept: the person changes it at first sign-in."
                + (refused is null ? string.Empty : $" The account is made but is not in {group}, so it cannot sign in to eve yet. {refused}")
        };
    }

    private async Task<JsonDocument> GraphAsync(HttpMethod method, string path, string token, JsonObject body, string refusal, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, $"{GraphBaseUri}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, cancellationToken);
        string payload = await response.Content.ReadAsStringAsync(cancellationToken);

        if ((int)response.StatusCode == 403)
            throw new InvalidOperationException(refusal);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Microsoft Graph {method} {path.Split('?')[0]} answered {(int)response.StatusCode}: {payload[..Math.Min(payload.Length, 300)]}");

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(payload) ? "{}" : payload);
    }
}
