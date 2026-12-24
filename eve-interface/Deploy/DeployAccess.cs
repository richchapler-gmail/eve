using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;


namespace maas.Deploy;

// A deployment grant is its own step so a failed role assignment cannot hide behind a green resource row.
// Rows are per grantee-purpose, and Optional changes whether the step fails, not whether the grant is reported.
public sealed record AccessGrant(
    string Role,
    string Scope,
    string Reason)
{
    // Whether the step fails when this grant does not land. A grant whose absence leaves a usable
    // deployment is reported rather than fatal.
    public bool Required { get; init; } = true;

    public string Mechanism { get; init; } = GrantMechanisms.Arm;

    // The grant on a whole shared parent this one stands in for, on an instance that shares it; null for every other grant.
    public AccessGrant? InPlaceOf { get; init; }
}

// What a read of one grant established. Absent and Unreadable are separate because they license
// different actions: absent is granted, unreadable is reported.
public enum AccessGrantState
{
    Held,
    Absent,
    Refused,
    Unreadable
}

public sealed record AccessGrantRead(AccessGrant Grant, AccessGrantState State, string Detail)
{
    public override string ToString()
        => State switch
        {
            AccessGrantState.Held => $"{Grant.Role} on {ScopeName} is granted",
            AccessGrantState.Absent => $"{Grant.Role} on {ScopeName} is NOT granted",
            AccessGrantState.Refused => $"{Grant.Role} on {ScopeName} could not be read - {Detail}",
            _ => $"{Grant.Role} on {ScopeName} could not be established - {Detail}"
        };

    // The last segment of the scope, which is the resource a reader recognises. A full ARM id is
    // accurate and unreadable on one line.
    public string ScopeName => Grant.Scope.Split('/').LastOrDefault() ?? Grant.Scope;
}

// Shared reading and applying for ARM role assignments.
public static class DeployAccess
{
    // ARM grants only, read from the manifest; a step can also make a Kusto grant, and ARM has no role by that name.
    public static IReadOnlyList<AccessGrant> GrantsFrom(string grantedBy, DeployContext context)
        => Declared(grantedBy, context).Where(grant => grant.Mechanism == GrantMechanisms.Arm).ToArray();

    // Every grant one step makes, on every plane. "self" is the declaring resource's ARM id, except on the Kusto plane, where it means the database.
    public static IReadOnlyList<AccessGrant> Declared(string grantedBy, DeployContext context)
    {
        var grants = new List<AccessGrant>();

        foreach (var resource in DeployManifest.Resources(context))
        {
            foreach (var grant in resource.Grants.Where(candidate => candidate.GrantedBy == grantedBy))
            {
                bool self = string.Equals(grant.Scope, "self", StringComparison.OrdinalIgnoreCase);

                string scope = self && grant.Mechanism != GrantMechanisms.Kusto
                    ? DeployManifest.ArmIdFor(resource.Id, context)
                    : grant.Scope;

                var whole = new AccessGrant(grant.Role, scope, grant.Reason) { Required = grant.Required, Mechanism = grant.Mechanism };

                if (context.SharesParents && grant.WhenShared is { } shared)
                    grants.AddRange(shared.Scopes.Select(part => whole with { Role = shared.Role, Scope = part, InPlaceOf = whole }));
                else
                    grants.Add(whole);
            }
        }

        return grants;
    }

    // The grants on a whole shared parent that these narrower ones stand in for, each once, to be taken away; none until every narrower one was
    // already held when the row started, since a role just granted can take minutes to work and the app would answer nobody meanwhile.
    public static IReadOnlyList<AccessGrant> Replaced(IReadOnlyList<AccessGrantRead> before)
        => before.Any(read => read.Grant.Required && read.State != AccessGrantState.Held)
            ? []
            : before.Select(read => read.Grant.InPlaceOf).OfType<AccessGrant>().Distinct().ToArray();

    // Takes each replaced grant from the principal, at its own scope alone, and returns what was refused.
    public static async Task<IReadOnlyList<string>> RemoveAsync(
        HttpClient http,
        string subscriptionId,
        string principalId,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();

        foreach (var grant in grants)
        {
            string scopeName = grant.Scope.Split('/').LastOrDefault() ?? grant.Scope;
            string? roleId = await ResolveRoleIdAsync(http, subscriptionId, grant.Role, cancellationToken);
            using var response = await DeployArm.GetRoleAssignmentsAsync(http, grant.Scope, principalId, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (roleId is null || !response.IsSuccessStatusCode)
            {
                failures.Add($"{grant.Role} on all of {scopeName} could not be read to take it away: {(int)response.StatusCode} {DeployArm.Trim(body)}");
                continue;
            }

            foreach (string assignment in DeployArm.AssignmentIds(body, grant.Scope, roleId))
            {
                using var deleted = await http.DeleteAsync($"{DeployArm.BaseUri}{assignment}?api-version={DeployArm.RoleAssignmentApiVersion}", cancellationToken);
                if (deleted.IsSuccessStatusCode)
                    log.Detail($"{grant.Role} on all of {scopeName} taken away; its own part is what it holds.");
                else
                    failures.Add($"{grant.Role} on all of {scopeName} could not be taken away: {(int)deleted.StatusCode} {DeployArm.Trim(await deleted.Content.ReadAsStringAsync(cancellationToken))}");
            }
        }

        return failures;
    }

    // resolveByName roles are looked up by name because some recorded GUIDs outlive the name Azure now resolves.
    // Null means the role was not found, so the caller reports the missing role instead of granting a dead GUID.
    public static async Task<string?> ResolveRoleIdAsync(
        HttpClient http,
        string subscriptionId,
        string role,
        CancellationToken cancellationToken)
    {
        var declared = DeployManifest.Roles().FirstOrDefault(
            candidate => string.Equals(candidate.Name, role, StringComparison.OrdinalIgnoreCase));

        return declared is { ResolveByName: true }
            ? await DeployArm.ResolveRoleDefinitionIdAsync(http, subscriptionId, role, cancellationToken)
            : DeployManifest.RoleId(role);
    }

    // Reads each grant and reports what it found, without changing anything.
    public static async Task<IReadOnlyList<AccessGrantRead>> ReadAsync(
        HttpClient http,
        string subscriptionId,
        string principalId,
        IReadOnlyList<AccessGrant> grants,
        CancellationToken cancellationToken)
    {
        var reads = new List<AccessGrantRead>();

        foreach (var grant in grants)
        {
            string? roleId = await ResolveRoleIdAsync(http, subscriptionId, grant.Role, cancellationToken);

            if (roleId == null)
            {
                reads.Add(new AccessGrantRead(
                    grant,
                    AccessGrantState.Unreadable,
                    $"no role definition named \"{grant.Role}\" exists on this subscription"));

                continue;
            }

            using var response = await DeployArm.GetRoleAssignmentsAsync(
                http, grant.Scope, principalId, cancellationToken);

            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                bool? holds = DeployArm.HoldsRole(body, grant.Scope, roleId);

                reads.Add(holds switch
                {
                    true => new AccessGrantRead(grant, AccessGrantState.Held, $"{(int)response.StatusCode}"),
                    false => new AccessGrantRead(grant, AccessGrantState.Absent, $"{(int)response.StatusCode}, no assignment of this role at this scope"),
                    _ => new AccessGrantRead(grant, AccessGrantState.Unreadable, $"{(int)response.StatusCode}, and the assignment list could not be read")
                });

                continue;
            }

            string detail = $"{(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}";

            reads.Add(response.StatusCode switch
            {
                HttpStatusCode.NotFound =>
                    new AccessGrantRead(grant, AccessGrantState.Absent, detail),

                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new AccessGrantRead(grant, AccessGrantState.Refused, detail),

                _ when DeployStepPresence.ReadsAsDenial(body) =>
                    new AccessGrantRead(grant, AccessGrantState.Refused, detail),

                _ => new AccessGrantRead(grant, AccessGrantState.Unreadable, detail)
            });
        }

        return reads;
    }

    // Exists requires every grant to be held; refused or unreadable reads stay Unknown because they do not prove absence.
    public static DeployStepPresence Describe(string subject, IReadOnlyList<AccessGrantRead> reads)
    {
        string[] evidence = reads.Select(read => read.ToString()).ToArray();

        var unreadable = reads
            .Where(read => read.State is AccessGrantState.Refused or AccessGrantState.Unreadable)
            .ToArray();

        if (unreadable.Length > 0)
            return DeployStepPresence
                .Unknown($"{unreadable.Length} of {LogDetail.Plural(reads.Count, "grant")} could not be read")
                .Showing([.. evidence, "nothing here says the grants are absent, only that they could not be established"]);

        var absent = reads.Where(read => read.State == AccessGrantState.Absent).ToArray();

        if (absent.Length == 0)
            return DeployStepPresence.Exists($"{subject}, {LogDetail.Plural(reads.Count, "grant")}").Showing(evidence);

        // An absent grant is a verdict about the world, so it is Missing even when it is optional.
        // Optional decides whether the STEP fails, not what the probe reports.
        var required = absent.Where(read => read.Grant.Required).ToArray();

        string missing = string.Join(", ", absent.Select(read => read.Grant.Role));

        return DeployStepPresence
            .Missing(required.Length > 0
                ? $"{subject} is missing {missing}"
                : $"{subject} is missing {missing}, none of them required")
            .Showing(evidence);
    }

    // Applies only grants that are not already held, so deterministic role-assignment names do not log "granted" on every run.
    // EnsureRoleAssignmentAsync gives all callers the same check-first behaviour and reports each grant's real outcome.
    public static async Task<AccessApplication> ApplyAsync(
        HttpClient http,
        string subscriptionId,
        string principalId,
        IReadOnlyList<AccessGrant> grants,
        IDeployStepLog log,
        string principalType,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        int granted = 0;
        int alreadyHeld = 0;

        foreach (var grant in grants)
        {
            string scopeName = grant.Scope.Split('/').LastOrDefault() ?? grant.Scope;

            string? roleId = await ResolveRoleIdAsync(http, subscriptionId, grant.Role, cancellationToken);

            if (roleId == null)
            {
                string unresolved =
                    $"No role definition named \"{grant.Role}\" exists on subscription {subscriptionId}, so it was not " +
                    $"granted on {scopeName}. {grant.Reason}";

                if (grant.Required)
                {
                    log.Error(unresolved);
                    failures.Add(unresolved);
                }
                else
                {
                    log.Detail($"{unresolved} This grant is optional, so the step continues.");
                }

                continue;
            }

            var outcome = await DeployArm.EnsureRoleAssignmentAsync(
                http, subscriptionId, grant.Scope, principalId, roleId, cancellationToken, principalType);

            if (outcome.Outcome == RoleGrantOutcome.AlreadyHeld)
            {
                alreadyHeld++;
                log.Detail($"{grant.Role} is already granted on {scopeName}.");
                continue;
            }

            if (outcome.Outcome == RoleGrantOutcome.Granted)
            {
                granted++;
                log.Detail($"{grant.Role} granted on {scopeName}.");
                continue;
            }

            string failure = $"{grant.Role} on {scopeName} was not granted ({outcome.Reason}). {grant.Reason}";

            if (grant.Required)
            {
                log.Error(failure);
                failures.Add(failure);
            }
            else
            {
                log.Detail($"{failure} This grant is optional, so the step continues.");
            }
        }

        return new AccessApplication(failures, granted, alreadyHeld);
    }
}

// AccessApplication reports what ApplyAsync did, not whether the step as a whole succeeded.
// Granted counts only new assignments, which is the number that can still need propagation.
public sealed record AccessApplication(IReadOnlyList<string> Failures, int Granted, int AlreadyHeld)
{
    public bool Ok => Failures.Count == 0;

    // Only a new assignment has to replicate through Entra. Nothing was created when this is false,
    // so a propagation wait would be thirty seconds spent waiting for no change.
    public bool NeedsPropagation => Granted > 0;

    public string Summary => Granted == 0
        ? $"{LogDetail.Plural(AlreadyHeld, "grant")} already held, nothing to write"
        : $"{LogDetail.Plural(Granted, "grant")} written, {AlreadyHeld} already held";
}
