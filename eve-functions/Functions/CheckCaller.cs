using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Functions;

// Who may invoke any of the functions: a token Easy Auth validated that carries the invoke app role.
// The role is assigned to people and to managed identities alike, so one check admits both; Easy Auth proves the token, and this proves its role.
public static class CheckCaller
{
    // Easy Auth's base64 JSON of the validated token's claims; it replaces any copy a client sends.
    public const string PrincipalHeader = "X-MS-CLIENT-PRINCIPAL";

    // A v2 token names its roles "roles"; Easy Auth may also report them under the long role claim type it names in role_typ.
    private const string RolesClaim = "roles";
    private const string LongRoleClaim = "http://schemas.microsoft.com/ws/2008/06/identity/claims/role";

    // Who the caller is, for the refusal and the log: a person's name or object id, or a managed identity's application id.
    private static readonly string[] CallerClaims = ["name", "preferred_username", "oid", "http://schemas.microsoft.com/identity/claims/objectidentifier", "azp", "appid"];

    // A person's token carries a delegated scope and a managed identity's never does, so the scope is what says a person is asking.
    private static readonly string[] ScopeClaims = ["scp", "http://schemas.microsoft.com/identity/claims/scope"];
    private static readonly string[] ObjectIdClaims = ["oid", "http://schemas.microsoft.com/identity/claims/objectidentifier"];

    // Whether the caller is the one managed identity named by its object id: false for a person, and whenever the id or the header is missing.
    public static bool IsIdentity(string? principalHeader, string? objectId, string role)
        => !string.IsNullOrWhiteSpace(objectId)
            && Run(principalHeader, role) is { Allowed: true, PersonId: null } caller
            && string.Equals(caller.ObjectId, objectId.Trim(), StringComparison.OrdinalIgnoreCase);

    public static CallerCheckResult Run(string? principalHeader, string? requiredRole)
    {
        string? role = requiredRole?.Trim();

        if (string.IsNullOrEmpty(role))
            return CallerCheckResult.Refused(
                $"{FunctionSettings.CallerRoleSetting} is not set, so no caller is allowed to invoke this function.");

        if (string.IsNullOrWhiteSpace(principalHeader))
            return CallerCheckResult.Refused(
                "The request carried no Entra token, so the caller cannot be named. Ask for a token for this app and send it as a Bearer header.");

        JsonObject? principal;
        try
        {
            string json = Encoding.UTF8.GetString(Convert.FromBase64String(principalHeader.Trim()));
            principal = JsonNode.Parse(json) as JsonObject;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or InvalidOperationException)
        {
            return CallerCheckResult.Refused($"The {PrincipalHeader} header is not base64 JSON, so the caller cannot be named.");
        }

        var claims = (principal?["claims"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        string? roleType = JsonKinds.StringOrNull(principal?["role_typ"]);

        string[] Values(params string?[] types)
            => claims
                .Where(claim => types.Any(type => type is not null
                    && string.Equals(JsonKinds.StringOrNull(claim["typ"]), type, StringComparison.OrdinalIgnoreCase)))
                .Select(claim => JsonKinds.StringOrNull(claim["val"])?.Trim())
                .Where(value => !string.IsNullOrEmpty(value))
                .Select(value => value!)
                .ToArray();

        string caller = CallerClaims.Select(type => Values(type).FirstOrDefault()).FirstOrDefault(value => value is not null)
            ?? "an unnamed caller";

        bool holdsRole = Values(RolesClaim, LongRoleClaim, roleType).Contains(role, StringComparer.Ordinal);
        string? objectId = Values(ObjectIdClaims).FirstOrDefault();
        string? personId = Values(ScopeClaims).Length > 0 ? objectId : null;

        return holdsRole
            ? new CallerCheckResult(true, $"{caller} holds {role}.", caller, personId, objectId)
            : new CallerCheckResult(false,
                $"{caller} does not hold the app role {role}, so it may not invoke this function. A Role Assignment step assigns it.",
                caller);
    }
}

// PersonId is the object id of a person signed in, and null for a managed identity, which acts for whoever it names.
public sealed record CallerCheckResult(bool Allowed, string Reason, string? Caller, string? PersonId = null, string? ObjectId = null)
{
    public static CallerCheckResult Refused(string reason) => new(false, reason, null);
}
