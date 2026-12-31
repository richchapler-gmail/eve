using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;

namespace maas.Deploy;

// Reading and granting on the three planes that are not ARM role assignments: Kusto database and table roles, Data Explorer cluster principals, and Entra app roles.
// Every grant reads first and writes only what is absent, so a run that changes nothing writes nothing.
public static class RoleAssignmentPlanes
{
    private const string ClusterApiVersion = "2023-08-15";
    private const string GraphBaseUri = "https://graph.microsoft.com/v1.0";
    private const string GraphScope = "https://graph.microsoft.com/.default";
    private const string TablePrefix = "table:";
    private const string MaterializedViewPrefix = "materialized-view:";

    // Two attempts per Kusto principal form, because a just-created identity and an unresolvable id both arrive as 400 and a wait tells them apart.
    private const int KustoAttemptsPerForm = 2;
    private static readonly TimeSpan KustoRetryDelay = TimeSpan.FromSeconds(20);

    private static readonly HttpClient Graph = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<IReadOnlyList<AccessGrantRead>> ReadAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        CancellationToken cancellationToken)
    {
        var reads = new List<AccessGrantRead>();

        var arm = grants.Where(grant => grant.Mechanism == GrantMechanisms.Arm).ToArray();
        if (arm.Length > 0)
        {
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
            reads.AddRange(await DeployAccess.ReadAsync(http, context.SubscriptionId, principal.ObjectId, arm, cancellationToken));
        }

        var kusto = grants.Where(grant => grant.Mechanism == GrantMechanisms.Kusto).ToArray();
        if (kusto.Length > 0)
            reads.AddRange(await ReadKustoAsync(credential, context, principal, kusto, DeployProbe.SilentLog, cancellationToken));

        var cluster = grants.Where(grant => grant.Mechanism == GrantMechanisms.DataExplorerCluster).ToArray();
        if (cluster.Length > 0)
            reads.AddRange(await ReadClusterAsync(credential, principal, cluster, cancellationToken));

        var appRoles = grants.Where(grant => grant.Mechanism == GrantMechanisms.AppRole).ToArray();
        if (appRoles.Length > 0)
            reads.AddRange(await ReadAppRolesAsync(credential, context, principal, appRoles, cancellationToken));

        return reads;
    }

    // Grants whatever the read found absent, plane by plane; returns the failures of required grants, empty when every one is held.
    public static async Task<IReadOnlyList<string>> ApplyAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();

        var arm = grants.Where(grant => grant.Mechanism == GrantMechanisms.Arm).ToArray();
        if (arm.Length > 0)
        {
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(5), cancellationToken);
            var applied = await DeployAccess.ApplyAsync(http, context.SubscriptionId, principal.ObjectId, arm, log, principal.PrincipalType, cancellationToken);
            failures.AddRange(applied.Failures);
        }

        var kusto = grants.Where(grant => grant.Mechanism == GrantMechanisms.Kusto).ToArray();
        if (kusto.Length > 0)
            failures.AddRange(await ApplyKustoAsync(credential, context, principal, kusto, log, cancellationToken));

        var cluster = grants.Where(grant => grant.Mechanism == GrantMechanisms.DataExplorerCluster).ToArray();
        if (cluster.Length > 0)
        {
            failures.AddRange(await ApplyClusterAsync(credential, context, principal, cluster, log, cancellationToken));

            // The person granted is the person deploying, and the table rows after this one run as them, so wait until Kusto honours it.
            if (failures.Count == 0 && principal.IsUser)
                failures.AddRange(await WaitForAdmissionAsync(credential, context, log, cancellationToken));
        }

        var appRoles = grants.Where(grant => grant.Mechanism == GrantMechanisms.AppRole).ToArray();
        if (appRoles.Length > 0)
            failures.AddRange(await ApplyAppRolesAsync(credential, context, principal, appRoles, log, cancellationToken));

        return failures;
    }

    // ---- Kusto: database and table roles -----------------------------------------------------------

    // The table a Kusto grant names, or null for the database.
    public static string? KustoTable(AccessGrant grant)
        => grant.Scope.StartsWith(TablePrefix, StringComparison.OrdinalIgnoreCase) ? grant.Scope[TablePrefix.Length..] : null;

    // The materialized view a Kusto grant names, or null; a view has its own admins, which .clear materialized-view data needs.
    public static string? KustoMaterializedView(AccessGrant grant)
        => grant.Scope.StartsWith(MaterializedViewPrefix, StringComparison.OrdinalIgnoreCase) ? grant.Scope[MaterializedViewPrefix.Length..] : null;

    public static string KustoCommand(AccessGrant grant, string databaseName, string principal, string note)
        => KustoTable(grant) is { } table
            ? $".add table ['{table}'] {grant.Role} ('{principal}') '{note}'"
            : KustoMaterializedView(grant) is { } view
                ? $".add materialized-view ['{view}'] {grant.Role} ('{principal}') '{note}'"
                : $".add database ['{databaseName}'] {grant.Role} ('{principal}') '{note}'";

    // The .show that lists who holds roles on the grant's database, table or materialized view.
    public static string KustoShowCommand(AccessGrant grant, string databaseName)
        => KustoTable(grant) is { } table
            ? $".show table ['{table}'] principals"
            : KustoMaterializedView(grant) is { } view
                ? $".show materialized-view ['{view}'] principals"
                : $".show database ['{databaseName}'] principals";

    private static async Task<IReadOnlyList<AccessGrantRead>> ReadKustoAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);

        if (located is null)
            return grants.Select(grant => new AccessGrantRead(grant, AccessGrantState.Absent,
                $"no Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)}")).ToArray();

        var (queryUri, databaseName) = located.Value;
        var kusto = new DataExplorerClient(queryUri, databaseName, credential, log);
        var reads = new List<AccessGrantRead>();
        var principalsByTarget = new Dictionary<string, IReadOnlyList<KustoDatabasePrincipals.Principal>?>(StringComparer.OrdinalIgnoreCase);

        foreach (var grant in grants)
        {
            string? table = KustoTable(grant);
            string? view = KustoMaterializedView(grant);
            string command = KustoShowCommand(grant, databaseName);
            var shown = grant with { Scope = (table ?? view) is { } entity ? $"{databaseName}/{entity}" : databaseName };

            if (!principalsByTarget.TryGetValue(command, out var principals))
                principalsByTarget[command] = principals = KustoDatabasePrincipals.Parse(await kusto.TryShowAsync(command, cancellationToken));

            if (principals is null)
            {
                reads.Add(new AccessGrantRead(shown, AccessGrantState.Unreadable, $"{command} -> no readable answer"));
                continue;
            }

            bool held = principal.KustoMatchIds.Any(id => table is not null
                ? KustoDatabasePrincipals.HoldsOnTable(principals, id, table, grant.Role)
                : view is not null
                    ? KustoDatabasePrincipals.HoldsOnMaterializedView(principals, id, view, grant.Role)
                    : KustoDatabasePrincipals.Holds(principals, id, grant.Role));

            reads.Add(new AccessGrantRead(shown, held ? AccessGrantState.Held : AccessGrantState.Absent,
                held ? command : $"{command} -> {KustoDatabasePrincipals.Describe(principals)}"));
        }

        return reads;
    }

    // `.add`, never `.set`: platform-kusto-grants-use-add-never-set.
    private static async Task<IReadOnlyList<string>> ApplyKustoAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);

        if (located is null)
            return [$"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist, so there is no database to grant on. Run the Azure Data Explorer step first."];

        var (queryUri, databaseName) = located.Value;
        var kusto = new DataExplorerClient(queryUri, databaseName, credential, log);
        var failures = new List<string>();
        var reads = await ReadKustoAsync(credential, context, principal, grants, log, cancellationToken);

        for (int index = 0; index < reads.Count; index++)
        {
            var read = reads[index];
            var declared = grants[index];

            if (read.State == AccessGrantState.Held)
            {
                log.Detail($"{read.Grant.Role} on {read.Grant.Scope} is already granted.");
                continue;
            }

            string? failure = await GrantKustoInEveryFormAsync(kusto, declared, databaseName, principal.KustoIdentifiers(context.TenantId), log, cancellationToken);

            if (failure is null)
                log.Detail($"{read.Grant.Role} granted on {read.Grant.Scope}.");
            else if (declared.Required)
                failures.Add(failure);
            else
                log.Detail($"{failure} This grant is optional, so the step continues.");
        }

        return failures;
    }

    private static async Task<string?> GrantKustoInEveryFormAsync(
        DataExplorerClient kusto,
        AccessGrant grant,
        string databaseName,
        IReadOnlyList<string> forms,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var attempts = new List<string>();

        foreach (string form in forms)
        {
            for (int attempt = 1; attempt <= KustoAttemptsPerForm; attempt++)
            {
                try
                {
                    await kusto.ExecuteAsync($"granting {grant.Role} as {form}", KustoCommand(grant, databaseName, form, "eve role assignment"), cancellationToken);
                    return null;
                }
                catch (InvalidOperationException ex)
                {
                    attempts.Add($"{form} attempt {attempt}: {ex.Message.Split('\n')[0].Trim()}");

                    if (attempt == KustoAttemptsPerForm)
                        break;

                    log.Detail($"granting {grant.Role} as {form} was refused; waiting {KustoRetryDelay.TotalSeconds:0}s in case the identity has not propagated yet");
                    await Task.Delay(KustoRetryDelay, cancellationToken);
                }
            }
        }

        return $"{grant.Role} on {KustoTable(grant) ?? KustoMaterializedView(grant) ?? databaseName} was not granted in any documented form. A 400 is a principal Kusto could not resolve rather than a rights failure, which would be 403. {grant.Reason} Attempts: {string.Join(" | ", attempts)}";
    }

    // ---- Data Explorer cluster principal assignments ---------------------------------------------------

    private static async Task<IReadOnlyList<AccessGrantRead>> ReadClusterAsync(
        TokenCredential credential,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
        var reads = new List<AccessGrantRead>();

        foreach (var grant in grants)
        {
            using var response = await http.GetAsync($"{DeployArm.BaseUri}{grant.Scope}/principalAssignments?api-version={ClusterApiVersion}", cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string where = $"GET principalAssignments -> {(int)response.StatusCode}";

            if (response.StatusCode == HttpStatusCode.NotFound)
                reads.Add(new AccessGrantRead(grant, AccessGrantState.Absent, $"{where}, no cluster"));
            else if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                reads.Add(new AccessGrantRead(grant, AccessGrantState.Refused, $"{where}: {DeployArm.Trim(body)}"));
            else if (!response.IsSuccessStatusCode)
                reads.Add(new AccessGrantRead(grant, AccessGrantState.Unreadable, $"{where}: {DeployArm.Trim(body)}"));
            else
                reads.Add(new AccessGrantRead(grant, ClusterHolds(body, principal.ObjectId, grant.Role) ? AccessGrantState.Held : AccessGrantState.Absent, where));
        }

        return reads;
    }

    // Matched by principal and role rather than by assignment name, so an assignment made under another name still counts and is never duplicated.
    public static bool ClusterHolds(string body, string principalId, string role)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                return false;

            return value.EnumerateArray().Any(assignment =>
                assignment.TryGetProperty("properties", out var properties)
                && properties.TryGetProperty("principalId", out var id)
                && string.Equals(id.GetString(), principalId, StringComparison.OrdinalIgnoreCase)
                && properties.TryGetProperty("role", out var held)
                && string.Equals(held.GetString(), role, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<IReadOnlyList<string>> ApplyClusterAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(5), cancellationToken);
        var failures = new List<string>();
        var reads = await ReadClusterAsync(credential, principal, grants, cancellationToken);

        foreach (var read in reads)
        {
            if (read.State == AccessGrantState.Held)
            {
                log.Detail($"{read.Grant.Role} on {read.ScopeName} is already granted.");
                continue;
            }

            // Named from the principal and role, so a re-run addresses the same assignment.
            string name = DeployArm.DeterministicGuid($"{read.Grant.Scope}|{principal.ObjectId}|{read.Grant.Role}");
            var body = new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["principalId"] = principal.ObjectId,
                    ["principalType"] = principal.IsUser ? "User" : "App",
                    ["role"] = read.Grant.Role,
                    ["tenantId"] = context.TenantId
                }
            };

            using var response = await http.PutAsync(
                $"{DeployArm.BaseUri}{read.Grant.Scope}/principalAssignments/{name}?api-version={ClusterApiVersion}",
                new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                log.Detail($"{read.Grant.Role} granted on {read.ScopeName}.");
                continue;
            }

            string failure = $"{read.Grant.Role} on {read.ScopeName} was not granted ({await WhyRefusedAsync(http, read.Grant.Scope, response, cancellationToken)}). {read.Grant.Reason}";

            if (read.Grant.Required)
                failures.Add(failure);
            else
                log.Detail($"{failure} This grant is optional, so the step continues.");
        }

        return failures;
    }

    // Azure refuses with the same 409 while the cluster stops for the night and while it is resized, so the cluster is asked which; the stop is then said in
    // the one sentence the retry and triage_errors know it by. Azure's own words stand whenever its state cannot be read.
    public static async Task<string> WhyRefusedAsync(HttpClient http, string scope, HttpResponseMessage refusal, CancellationToken cancellationToken)
    {
        string said = $"{(int)refusal.StatusCode} {refusal.ReasonPhrase}: {DeployArm.Trim(await refusal.Content.ReadAsStringAsync(cancellationToken))}";
        if (refusal.StatusCode != HttpStatusCode.Conflict)
            return said;

        int databases = scope.IndexOf("/databases/", StringComparison.OrdinalIgnoreCase);
        string cluster = databases < 0 ? scope : scope[..databases];
        try
        {
            using var response = await http.GetAsync($"{DeployArm.BaseUri}{cluster}?api-version={ClusterApiVersion}", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return said;
            var (state, _) = DeployAzureDataExplorer.ReadCluster(await response.Content.ReadAsStringAsync(cancellationToken));
            return DataExplorerStoppedFailure.IsStopState(state) ? DataExplorerStoppedFailure.NotRunning(cluster[(cluster.LastIndexOf('/') + 1)..], state) : said;
        }
        catch (Exception failure) when (failure is HttpRequestException or JsonException or KeyNotFoundException || failure is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return said;
        }
    }

    // A principal assignment can take a few minutes to be honoured; the cluster answers .show tables once it is.
    private static async Task<IReadOnlyList<string>> WaitForAdmissionAsync(
        TokenCredential credential,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);

        if (located is null)
            return [$"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist, so there is nothing to be admitted to."];

        var kusto = new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, log);

        for (int attempt = 1; attempt <= 15; attempt++)
        {
            if (await kusto.TryShowAsync(".show tables", cancellationToken) is not null)
            {
                log.Detail($"{located.Value.DatabaseName} admits you.");
                return [];
            }

            log.Detail($"{located.Value.DatabaseName} does not admit you yet; trying again in 20 seconds");
            await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
        }

        return [$"{located.Value.DatabaseName} still does not admit you five minutes after the grant; run this row again."];
    }

    // ---- Entra app roles on the application registration ------------------------------------------------

    // The registration's service principal and the id of each role it defines, by value; null when the registration is absent.
    private sealed record AppRoleResource(string ServicePrincipalId, IReadOnlyDictionary<string, string> RoleIds);

    // Found by the registration's appId, because a display name is not unique and another principal of the same name would be taken for it.
    private static async Task<AppRoleResource?> ReadAppRoleResourceAsync(string token, DeployContext context, CancellationToken cancellationToken)
    {
        string byName = Uri.EscapeDataString($"displayName eq '{context.ApplicationRegistrationName}'");
        using var application = await GraphAsync(HttpMethod.Get, $"applications?$filter={byName}&$select=appId", token, null, cancellationToken);
        string? appId = application.RootElement.GetProperty("value").EnumerateArray()
            .Select(item => item.TryGetProperty("appId", out var id) ? id.GetString() : null)
            .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));

        if (appId is null)
            return null;

        string filter = Uri.EscapeDataString($"appId eq '{appId}'");
        using var found = await GraphAsync(HttpMethod.Get, $"servicePrincipals?$filter={filter}&$select=id,appRoles", token, null, cancellationToken);

        var servicePrincipal = found.RootElement.GetProperty("value").EnumerateArray().FirstOrDefault();

        if (servicePrincipal.ValueKind != JsonValueKind.Object)
            return null;

        var roles = new Dictionary<string, string>(StringComparer.Ordinal);

        if (servicePrincipal.TryGetProperty("appRoles", out var appRoles) && appRoles.ValueKind == JsonValueKind.Array)
            foreach (var role in appRoles.EnumerateArray())
                if (role.TryGetProperty("value", out var value) && role.TryGetProperty("id", out var id) && value.GetString() is { } name && id.GetString() is { } roleId)
                    roles[name] = roleId;

        return new AppRoleResource(servicePrincipal.GetProperty("id").GetString()!, roles);
    }

    // A person's assignments are listed under users, a managed identity's under servicePrincipals.
    private static string AssignmentsPath(RoleAssignmentPrincipal principal)
        => $"{(principal.IsUser ? "users" : "servicePrincipals")}/{principal.ObjectId}/appRoleAssignments";

    public static bool AppRoleHeld(JsonElement assignments, string resourceId, string appRoleId)
        => assignments.TryGetProperty("value", out var value)
           && value.ValueKind == JsonValueKind.Array
           && value.EnumerateArray().Any(assignment =>
               string.Equals(assignment.TryGetProperty("resourceId", out var resource) ? resource.GetString() : null, resourceId, StringComparison.OrdinalIgnoreCase)
               && string.Equals(assignment.TryGetProperty("appRoleId", out var role) ? role.GetString() : null, appRoleId, StringComparison.OrdinalIgnoreCase));

    private static async Task<IReadOnlyList<AccessGrantRead>> ReadAppRolesAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        CancellationToken cancellationToken)
    {
        try
        {
            string token = (await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
            var resource = await ReadAppRoleResourceAsync(token, context, cancellationToken);

            if (resource is null)
                return grants.Select(grant => new AccessGrantRead(grant, AccessGrantState.Absent,
                    $"no service principal for {context.ApplicationRegistrationName}; deploy the Azure Application Registration step")).ToArray();

            using var assignments = await GraphAsync(HttpMethod.Get, AssignmentsPath(principal), token, null, cancellationToken);

            return grants.Select(grant => resource.RoleIds.TryGetValue(grant.Role, out string? roleId)
                    ? new AccessGrantRead(grant, AppRoleHeld(assignments.RootElement, resource.ServicePrincipalId, roleId) ? AccessGrantState.Held : AccessGrantState.Absent, $"GET {AssignmentsPath(principal)}")
                    : new AccessGrantRead(grant, AccessGrantState.Absent, $"{context.ApplicationRegistrationName} defines no app role {grant.Role}; deploy the Azure Application Registration step"))
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return grants.Select(grant => new AccessGrantRead(grant, AccessGrantState.Unreadable, ex.Message.Split('\n')[0].Trim())).ToArray();
        }
    }

    private static async Task<IReadOnlyList<string>> ApplyAppRolesAsync(
        TokenCredential credential,
        DeployContext context,
        RoleAssignmentPrincipal principal,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string token = (await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
        var resource = await ReadAppRoleResourceAsync(token, context, cancellationToken);

        if (resource is null)
            return [$"{context.ApplicationRegistrationName} has no service principal, so there is no app role to assign. Run the Azure Application Registration step first."];

        var failures = new List<string>();
        var reads = await ReadAppRolesAsync(credential, context, principal, grants, cancellationToken);

        foreach (var read in reads)
        {
            if (read.State == AccessGrantState.Held)
            {
                log.Detail($"{read.Grant.Role} on {context.ApplicationRegistrationName} is already assigned.");
                continue;
            }

            if (!resource.RoleIds.TryGetValue(read.Grant.Role, out string? roleId))
            {
                failures.Add($"{context.ApplicationRegistrationName} defines no app role {read.Grant.Role}. Run the Azure Application Registration step first.");
                continue;
            }

            try
            {
                using var _ = await GraphAsync(
                    HttpMethod.Post,
                    $"servicePrincipals/{resource.ServicePrincipalId}/appRoleAssignedTo",
                    token,
                    new JsonObject { ["principalId"] = principal.ObjectId, ["resourceId"] = resource.ServicePrincipalId, ["appRoleId"] = roleId },
                    cancellationToken);

                log.Detail($"{read.Grant.Role} assigned on {context.ApplicationRegistrationName}.");
            }
            catch (InvalidOperationException ex)
            {
                string failure = $"{read.Grant.Role} on {context.ApplicationRegistrationName} was not assigned ({ex.Message.Split('\n')[0].Trim()}). {read.Grant.Reason}";

                if (read.Grant.Required)
                    failures.Add(failure);
                else
                    log.Detail($"{failure} This grant is optional, so the step continues.");
            }
        }

        return failures;
    }

    private static async Task<JsonDocument> GraphAsync(HttpMethod method, string path, string token, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, $"{GraphBaseUri}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await Graph.SendAsync(request, cancellationToken);
        string payload = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Microsoft Graph {method} {path} -> {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(payload)}");

        return JsonDocument.Parse(string.IsNullOrWhiteSpace(payload) ? "{}" : payload);
    }
}
