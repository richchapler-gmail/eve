using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;

namespace maas.Deploy;

// The security group whose members may use Eve MCP, locked to the people the manifest declares, those add_user made for it and the person deploying: missing
// ones are added, others taken out.
// Nobody is invited, since the tenant refuses guest invitations; a declared account marked create is made in this tenant, any other one missing fails the row.
// decision-eve-users-are-a-security-group-the-gateway-checks
public sealed class DeployEveUsers : IDeployStep
{
    public const string StepId = "azure-eve-users";
    private const string GraphScope = "https://graph.microsoft.com/.default";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string?> _signedInObjectId;

    public DeployEveUsers(Func<string, TokenCredential> credentialFactory, Func<string?> signedInObjectId)
    {
        _credentialFactory = credentialFactory;
        _signedInObjectId = signedInObjectId;
    }

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => Name(context);

    // Named for the instance's group, as the registration is.
    public static string Name(DeployContext context) => $"{context.PermanentPrefix}users";

    // One person in the tenant, as Graph lists a group's members or finds a user.
    public sealed record Person(string Id, string? Mail, string? UserPrincipalName, IReadOnlyList<string> OtherMails, string? MadeFor = null)
    {
        public bool Answers(string email)
            => string.Equals(Mail, email, StringComparison.OrdinalIgnoreCase)
               || string.Equals(UserPrincipalName, email, StringComparison.OrdinalIgnoreCase)
               || OtherMails.Contains(email, StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<Person> People(JsonElement page)
        => page.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
                .Select(item => new Person(
                    DeployAzureApplicationRegistration.GetString(item, "id") ?? string.Empty,
                    DeployAzureApplicationRegistration.GetString(item, "mail"),
                    DeployAzureApplicationRegistration.GetString(item, "userPrincipalName"),
                    item.TryGetProperty("otherMails", out var others) && others.ValueKind == JsonValueKind.Array
                        ? others.EnumerateArray().Where(other => other.ValueKind == JsonValueKind.String).Select(other => other.GetString()!).ToArray()
                        : [],
                    DeployAzureApplicationRegistration.GetString(item, maas.Data.AddUser.MadeForField)))
                .Where(person => person.Id.Length > 0)
                .ToArray()
            : [];

    // The declared addresses no member answers to; the person deploying is checked by object id, since their sign-in name may not be an address.
    public static IReadOnlyList<string> MissingMembers(IReadOnlyList<string> declared, IReadOnlyList<Person> members, string? signedInObjectId)
    {
        var missing = declared.Where(email => !members.Any(member => member.Answers(email))).ToList();
        if (!string.IsNullOrWhiteSpace(signedInObjectId) && !members.Any(member => string.Equals(member.Id, signedInObjectId, StringComparison.OrdinalIgnoreCase)))
            missing.Insert(0, "you, the person deploying");
        return missing;
    }

    // Members neither declared, nor made for this very group by add_user, nor the person deploying; the group is locked, so these are taken out.
    // decision-people-add-user-made-stay-in-eve-users
    // Nobody declared means the local settings file is missing, not that the group should be emptied, so no one is taken out then.
    public static IReadOnlyList<Person> UndeclaredMembers(IReadOnlyList<string> declared, IReadOnlyList<Person> members, string? signedInObjectId, string group)
        => declared.Count == 0 ? Array.Empty<Person>() : members.Where(member => !declared.Any(member.Answers)
                && !string.Equals(member.MadeFor, group, StringComparison.Ordinal)
                && !string.Equals(member.Id, signedInObjectId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    // Members nobody declared who stay in for their mark alone, named at every run so one nobody remembers is seen.
    public static IReadOnlyList<Person> KeptByMark(IReadOnlyList<string> declared, IReadOnlyList<Person> members, string? signedInObjectId, string group)
        => members.Where(member => string.Equals(member.MadeFor, group, StringComparison.Ordinal) && !declared.Any(member.Answers)
                && !string.Equals(member.Id, signedInObjectId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    // The person deploying is often also declared by address, and Graph refuses adding a member twice in one group, so each account is added once.
    public static List<(string Label, string ObjectId)> OncePerAccount(IEnumerable<(string Label, string ObjectId)> toAdd)
        => toAdd.DistinctBy(item => item.ObjectId, StringComparer.OrdinalIgnoreCase).ToList();

    // A security group, not a Microsoft 365 group: Entra puts only security groups in a token's groups claim.
    public static Dictionary<string, object> GroupBody(DeployContext context) => new(StringComparer.Ordinal)
    {
        ["displayName"] = Name(context),
        ["mailNickname"] = Name(context),
        ["mailEnabled"] = false,
        ["securityEnabled"] = true,
        ["description"] = "The people who may use Eve MCP. Eve MCP refuses a token that does not carry this group."
    };

    // A new account of this tenant, with a password nobody is shown; the owner resets it in Entra for a temporary one, which must be changed at first
    // sign-in.
    public static Dictionary<string, object> UserBody(string email, string displayName, string password) => new(StringComparer.Ordinal)
    {
        ["accountEnabled"] = true,
        ["displayName"] = displayName,
        ["mailNickname"] = email.Split('@')[0],
        ["userPrincipalName"] = email,
        ["passwordProfile"] = new Dictionary<string, object> { ["forceChangePasswordNextSignIn"] = true, ["password"] = password }
    };

    // Random and long, with every kind of character Entra's complexity rule counts, and never written anywhere but the request.
    public static string UnknownPassword()
        => System.Security.Cryptography.RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%^*-_", 28) + "Aa7!";

    public static string HowToSignIn(string email)
        => $"created {email}; nobody knows its password, so in the Microsoft Entra admin center open Entra ID, Users, {email}, press Reset password for a temporary one, and change it at first sign-in";

    // What the row says of a declared person Entra does not hold, so the owner can create them and run it
    // again.
    public static string NotInTenant(IReadOnlyList<string> emails)
        => $"{string.Join(", ", emails)} {(emails.Count == 1 ? "is" : "are")} not in the tenant; create each in the Microsoft Entra admin center (Entra ID, Users, New user, Create new user) with that user principal name, then deploy this row again";

    public static Dictionary<string, object> MemberReference(string objectId) => new(StringComparer.Ordinal)
    {
        ["@odata.id"] = $"https://graph.microsoft.com/v1.0/directoryObjects/{objectId}"
    };

    // The group's object id, which Eve MCP's policy requires in a token's groups claim; null when the group does not exist yet.
    public static async Task<string?> ResolveGroupIdAsync(TokenCredential credential, DeployContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credential);
        string token = (await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
        return await FindGroupIdAsync(token, Name(context), cancellationToken);
    }

    // The tenant's default domain, where add_user makes an account's address; null when this sign-in may not read it.
    public static async Task<string?> ResolveDefaultDomainAsync(TokenCredential credential, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credential);
        string token = (await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
        try
        {
            using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get, "organization?$select=verifiedDomains", token, null, cancellationToken);
            return page is null ? null : maas.Data.AddUser.DefaultDomain(page.RootElement);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DeployAzureApplicationRegistration.GraphForbiddenException)
        {
            return null;
        }
    }

    private static async Task<string?> FindGroupIdAsync(string token, string name, CancellationToken cancellationToken)
    {
        using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get,
            $"groups?$filter=displayName eq '{name}' and securityEnabled eq true&$select=id,displayName", token, null, cancellationToken);
        return page is null ? null : People(page.RootElement).FirstOrDefault()?.Id;
    }

    private static async Task<IReadOnlyList<Person>> MembersAsync(string token, string groupId, CancellationToken cancellationToken)
    {
        using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get,
            $"groups/{groupId}/members?$select=id,mail,userPrincipalName,otherMails,{maas.Data.AddUser.MadeForField}&$top=999", token, null, cancellationToken);
        return page is null ? [] : People(page.RootElement);
    }

    private static async Task<Person?> FindPersonAsync(string token, string email, CancellationToken cancellationToken)
    {
        string quoted = email.Replace("'", "''", StringComparison.Ordinal);
        using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get,
            $"users?$filter=mail eq '{quoted}' or userPrincipalName eq '{quoted}'&$select=id,mail,userPrincipalName,otherMails", token, null, cancellationToken);
        return page is null ? null : People(page.RootElement).FirstOrDefault();
    }

    // A member's last sign-in as one line: when, to what, and what Entra said, naming any Conditional Access policy that refused it.
    // Read after the group is reconciled, so a person who cannot sign in shows why on Deploy rather than only in the Entra admin center.
    public static string? LastSignIn(JsonElement page)
    {
        if (!page.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
            return null;

        var signIn = value[0];
        string when = DeployAzureApplicationRegistration.GetString(signIn, "createdDateTime") ?? "an unknown time";
        string app = DeployAzureApplicationRegistration.GetString(signIn, "appDisplayName") ?? "an unknown app";
        int code = signIn.TryGetProperty("status", out var status) && status.TryGetProperty("errorCode", out var error) && error.TryGetInt32(out int number) ? number : 0;
        string reason = status.ValueKind == JsonValueKind.Object ? DeployAzureApplicationRegistration.GetString(status, "failureReason") ?? "" : "";
        string access = DeployAzureApplicationRegistration.GetString(signIn, "conditionalAccessStatus") ?? "notApplied";

        string[] refusedBy = signIn.TryGetProperty("appliedConditionalAccessPolicies", out var applied) && applied.ValueKind == JsonValueKind.Array
            ? applied.EnumerateArray()
                .Where(policy => string.Equals(DeployAzureApplicationRegistration.GetString(policy, "result"), "failure", StringComparison.OrdinalIgnoreCase))
                .Select(policy => DeployAzureApplicationRegistration.GetString(policy, "displayName") ?? "an unnamed policy")
                .ToArray()
            : [];

        string outcome = code == 0 ? "succeeded" : $"failed with {code}, {reason.TrimEnd('.')}";
        string policies = refusedBy.Length > 0 ? $"; refused by Conditional Access policy {string.Join(", ", refusedBy)}" : $"; Conditional Access {access}";
        return $"{when} to {app} {outcome}{policies}";
    }

    // Each enabled Conditional Access policy as one line: who it covers, who it leaves out, and what it demands.
    public static IReadOnlyList<string> ConditionalAccessPolicies(JsonElement page)
        => page.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
                .Where(policy => !string.Equals(DeployAzureApplicationRegistration.GetString(policy, "state"), "disabled", StringComparison.OrdinalIgnoreCase))
                .Select(policy =>
                {
                    string name = DeployAzureApplicationRegistration.GetString(policy, "displayName") ?? "an unnamed policy";
                    string state = DeployAzureApplicationRegistration.GetString(policy, "state") ?? "unknown";
                    JsonElement users = policy.TryGetProperty("conditions", out var conditions) && conditions.TryGetProperty("users", out var found) ? found : default;
                    string covers = Listed(users, "includeUsers", "includeGroups", "includeRoles");
                    string leavesOut = Listed(users, "excludeUsers", "excludeGroups", "excludeRoles");
                    string demands = policy.TryGetProperty("grantControls", out var grant) && grant.ValueKind == JsonValueKind.Object
                        && grant.TryGetProperty("builtInControls", out var controls) && controls.ValueKind == JsonValueKind.Array
                        ? string.Join($" {DeployAzureApplicationRegistration.GetString(grant, "operator") ?? "OR"} ", controls.EnumerateArray().Select(control => control.GetString()))
                        : "session controls only";
                    return $"{name} ({state}): covers {covers}; leaves out {leavesOut}; demands {demands}";
                })
                .ToArray()
            : [];

    private static string Listed(JsonElement users, params string[] names)
    {
        if (users.ValueKind != JsonValueKind.Object)
            return "nobody named";
        var listed = names
            .Where(name => users.TryGetProperty(name, out var items) && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0)
            .Select(name => $"{name.Replace("include", "").Replace("exclude", "").ToLowerInvariant()} {string.Join(", ", users.GetProperty(name).EnumerateArray().Select(item => item.GetString()))}")
            .ToArray();
        return listed.Length == 0 ? "nobody named" : string.Join("; ", listed);
    }

    private static readonly TimeSpan SignInReportBudget = TimeSpan.FromSeconds(20);

    // Reading sign-ins and policies needs Graph rights the deploy sign-in may not hold; a refusal is said, never fails the row, since the group is already right.
    private static async Task ReportSignInsAsync(string token, IReadOnlyList<string> declared, IDeployStepLog log, CancellationToken cancellationToken)
    {
        foreach (string email in declared)
        {
            // Entra's sign-in log often takes a minute or more and then answers 429, so it gets a short budget of its own: a report, never the step's wait.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(SignInReportBudget);
            try
            {
                string quoted = email.Replace("'", "''", StringComparison.Ordinal);
                using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get,
                    $"auditLogs/signIns?$filter=userPrincipalName eq '{quoted}'&$top=1", token, null, budget.Token);
                log.Detail($"{email} last signed in {(page is null ? null : LastSignIn(page.RootElement)) ?? "never, as far as Entra's sign-in log holds"}");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                log.Detail($"{email}'s sign-ins were not read, since Entra's sign-in log did not answer within {SignInReportBudget.TotalSeconds:0} seconds");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.Detail($"{email}'s sign-ins could not be read ({ex.Message}); reading them needs AuditLog.Read.All and a role such as Reports Reader or Global Reader");
            }
        }

        try
        {
            using var policies = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get, "identity/conditionalAccess/policies", token, null, cancellationToken);
            IReadOnlyList<string> lines = policies is null ? [] : ConditionalAccessPolicies(policies.RootElement);
            log.Detail(lines.Count == 0 ? "No Conditional Access policy is on in this tenant." : $"Conditional Access: {string.Join(" | ", lines)}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Detail($"Conditional Access policies could not be read ({ex.Message}); reading them needs Policy.Read.All");
        }
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            string token = (await _credentialFactory(context.TenantId).GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
            string name = Name(context);
            string? groupId = await FindGroupIdAsync(token, name, cancellationToken);
            if (groupId is null)
                return DeployStepPresence.Missing(name).Showing($"GET groups?$filter=displayName eq '{name}' -> no security group", "deploy this step to create it and add its members");

            var declared = DeployManifest.MembersFor(Id);
            var members = await MembersAsync(token, groupId, cancellationToken);
            var missing = MissingMembers(declared, members, _signedInObjectId())
                .Concat(UndeclaredMembers(declared, members, _signedInObjectId(), name).Select(extra => $"no undeclared member such as {extra.Mail ?? extra.UserPrincipalName ?? extra.Id}"))
                .ToArray();
            var evidence = new[]
            {
                $"GET groups?$filter=displayName eq '{name}' -> {groupId}",
                $"{LogDetail.Plural(members.Count, "member")}; the manifest declares {string.Join(", ", declared)}"
            };
            return (missing.Length == 0
                ? DeployStepPresence.Exists($"{name} | {LogDetail.Plural(members.Count, "member")}")
                : DeployStepPresence.Differs($"{name} does not yet hold {string.Join(", ", missing)}")).Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        string name = Name(context);
        try
        {
            string token = (await _credentialFactory(context.TenantId).GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
            string? groupId = await FindGroupIdAsync(token, name, cancellationToken);
            if (groupId is null)
            {
                log.Step($"Creating the security group {name}");
                using var created = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Post, "groups", token, GroupBody(context), cancellationToken)
                    ?? throw new InvalidOperationException($"Creating {name} returned no response.");
                groupId = DeployAzureApplicationRegistration.GetString(created.RootElement, "id")
                    ?? throw new InvalidOperationException($"{name} was created but reported no object id.");
            }
            else
                log.Detail($"{name} already exists ({groupId}); reusing it.");

            var members = await MembersAsync(token, groupId, cancellationToken);
            var toAdd = new List<(string Label, string ObjectId)>();

            if (_signedInObjectId() is { Length: > 0 } you && !members.Any(member => string.Equals(member.Id, you, StringComparison.OrdinalIgnoreCase)))
                toAdd.Add(("you", you));

            var absent = new List<string>();
            var creatable = DeployManifest.MembersToCreateFor(Id).ToDictionary(member => member.Email, member => member.DisplayName, StringComparer.OrdinalIgnoreCase);
            foreach (string email in DeployManifest.MembersFor(Id).Where(email => !members.Any(member => member.Answers(email))))
            {
                var person = await FindPersonAsync(token, email, cancellationToken);
                if (person is null && creatable.TryGetValue(email, out var displayName))
                {
                    log.Step($"Creating {email} in the tenant");
                    using var created = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Post, "users", token, UserBody(email, displayName, UnknownPassword()), cancellationToken)
                        ?? throw new InvalidOperationException($"Creating {email} returned no response.");
                    string userId = DeployAzureApplicationRegistration.GetString(created.RootElement, "id")
                        ?? throw new InvalidOperationException($"{email} was created but reported no object id.");
                    log.Detail(HowToSignIn(email));
                    toAdd.Add((email, userId));
                }
                else if (person is null)
                    absent.Add(email);
                else
                    toAdd.Add((email, person.Id));
            }

            toAdd = OncePerAccount(toAdd);
            foreach (var (label, objectId) in toAdd)
            {
                log.Step($"Adding {label} to {name}");
                using var _ = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Post, $"groups/{groupId}/members/$ref", token, MemberReference(objectId), cancellationToken);
            }

            var extras = UndeclaredMembers(DeployManifest.MembersFor(Id), members, _signedInObjectId(), name);
            foreach (var extra in extras)
            {
                log.Step($"Taking {extra.Mail ?? extra.UserPrincipalName ?? extra.Id} out of {name}, since the manifest does not declare them and add_user did not make them for it");
                using var _ = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Delete, $"groups/{groupId}/members/{extra.Id}/$ref", token, null, cancellationToken);
            }

            var kept = KeptByMark(DeployManifest.MembersFor(Id), members, _signedInObjectId(), name).Select(person => $"{person.UserPrincipalName ?? person.Mail ?? "no address"} ({person.Id})").ToArray();
            await ReportSignInsAsync(token, DeployManifest.MembersFor(Id), log, cancellationToken);

            if (absent.Count > 0)
            {
                string refused = NotInTenant(absent);
                log.Error(refused);
                return DeployStepResult.Failed(refused);
            }

            string summary = $"{name} holds {LogDetail.Plural(members.Count + toAdd.Count - extras.Count, "member")}; {(toAdd.Count == 0 ? "nobody was missing" : "added " + string.Join(", ", toAdd.Select(item => item.Label)))}{(kept.Length == 0 ? "" : $"; in it only because add_user made them: {string.Join(", ", kept)}")}";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string>
            {
                ["Name"] = name,
                ["Group ID"] = groupId,
                ["Members"] = (members.Count + toAdd.Count - extras.Count).ToString(System.Globalization.CultureInfo.InvariantCulture)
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
