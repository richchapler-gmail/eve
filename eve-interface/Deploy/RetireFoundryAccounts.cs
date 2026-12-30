using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// Deletes the two Foundry accounts evef replaced on December 14, which the owner agreed to; it goes with its row's calls once a deploy has run it clean.
// Nothing here purges, so Azure can still give a deleted account back for 48 hours.
internal static class RetireFoundryAccounts
{
    private const string AccountApiVersion = "2025-06-01";
    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    // The names the account had before it was {prefix}f, in this instance's own group; never the one in use, whatever it comes to be called.
    public static IReadOnlyList<string> AccountIds(DeployContext context)
        => [.. new[] { "aif", "if" }
            .Select(code => $"{context.PermanentPrefix}{code}")
            .Where(name => !string.Equals(name, context.FoundryAccountName, StringComparison.OrdinalIgnoreCase))
            .Select(name => $"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}/providers/Microsoft.CognitiveServices/accounts/{name}")];

    public static async Task<IReadOnlyList<string>> ReadStandingAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        var standing = new List<string>();
        foreach (string id in AccountIds(context))
            if (await StandsAsync(http, id, cancellationToken))
                standing.Add(id);
        return standing;
    }

    // The probe: an account still standing is a difference Deploy removes.
    public static DeployStepPresence WithoutStanding(DeployStepPresence presence, IReadOnlyList<string> standing)
        => standing.Count == 0 || presence.State != DeployStepPresenceState.Exists
            ? presence
            : DeployStepPresence.Differs($"{presence.Detail} - {string.Join(" and ", standing.Select(NameOf))} still there, and Deploy deletes what this account replaced") with { Evidence = presence.Evidence };

    // Each account whole: the roles given on it, its deployments and projects, which Azure wants gone first, then the account itself.
    public static async Task RunAsync(HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        foreach (string id in await ReadStandingAsync(http, context, cancellationToken))
        {
            log.Step($"Deleting {NameOf(id)}, which {context.FoundryAccountName} replaced");

            var roles = (await ListAsync(http, $"{id}/providers/Microsoft.Authorization/roleAssignments?api-version={DeployArm.RoleAssignmentApiVersion}", cancellationToken))
                .Where(role => string.Equals(role.GetProperty("properties").GetProperty("scope").GetString()?.TrimEnd('/'), id, StringComparison.OrdinalIgnoreCase))
                .Select(IdOf).ToArray();
            foreach (string role in roles)
                await DeleteAsync(http, role, DeployArm.RoleAssignmentApiVersion, cancellationToken);

            var held = new List<string>();
            foreach (string kind in new[] { "deployments", "projects" })
                held.AddRange((await ListAsync(http, $"{id}/{kind}?api-version={AccountApiVersion}", cancellationToken)).Select(IdOf));
            foreach (string child in held)
                await DeleteAsync(http, child, AccountApiVersion, cancellationToken);

            await DeleteAsync(http, id, AccountApiVersion, cancellationToken);
            log.Detail($"{NameOf(id)} deleted, with {roles.Length} roles given on it and {string.Join(", ", held.Select(child => string.Join(' ', child.Split('/')[^2..])).DefaultIfEmpty("nothing in it"))}");
        }
    }

    private static string NameOf(string id) => id.Split('/')[^1];

    private static string IdOf(JsonElement resource) => resource.GetProperty("id").GetString()!;

    // Deleted and seen gone, since Azure answers 202 while it still deletes and refuses the parent until the child has left.
    private static async Task DeleteAsync(HttpClient http, string id, string apiVersion, CancellationToken cancellationToken)
    {
        using (var response = await http.DeleteAsync($"{DeployArm.BaseUri}{id}?api-version={apiVersion}", cancellationToken))
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
                throw await RefusedAsync($"{NameOf(id)} could not be deleted", response, cancellationToken);

        var clock = DeployArm.Drill.Value?.Clock ?? TimeProvider.System;
        var started = clock.GetUtcNow();
        while (await StandsAsync(http, id, cancellationToken, apiVersion))
        {
            if (clock.GetUtcNow() - started >= DeleteTimeout)
                throw new InvalidOperationException($"{NameOf(id)} was still there {DeleteTimeout.TotalMinutes:0} minutes after Azure took its delete");
            await Task.Delay(PollInterval, clock, cancellationToken);
        }
    }

    private static async Task<bool> StandsAsync(HttpClient http, string id, CancellationToken cancellationToken, string apiVersion = AccountApiVersion)
    {
        using var response = await http.GetAsync($"{DeployArm.BaseUri}{id}?api-version={apiVersion}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return false;
        return response.IsSuccessStatusCode ? true : throw await RefusedAsync($"{NameOf(id)} could not be read", response, cancellationToken);
    }

    private static async Task<IReadOnlyList<JsonElement>> ListAsync(HttpClient http, string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(DeployArm.BaseUri + path, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await RefusedAsync($"{path.Split('?')[0].Split('/')[^1]} could not be listed", response, cancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return [.. document.RootElement.GetProperty("value").EnumerateArray().Select(item => item.Clone())];
    }

    private static async Task<InvalidOperationException> RefusedAsync(string what, HttpResponseMessage response, CancellationToken cancellationToken)
        => new($"{what}: {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(await response.Content.ReadAsStringAsync(cancellationToken))}");
}
