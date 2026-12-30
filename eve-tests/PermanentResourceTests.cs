using System.Net.Http;
using System.Net;
using System.Text.Json;
using maas.Deploy;

namespace maas.Tests;

// Guards the permanent-resource pattern; an unconvergeable difference must beat a convergeable one.
// See decision-permanent-resources-are-reported-never-replaced.
public sealed class PermanentResourceTests
{
    private const string Region = "westus3";

    private static PermanentSetting Key(string path, string expected)
        => new(PermanentSettingKind.Key, path, expected, $"necessary because something needs {path}");

    private static PermanentSetting Guard(string path, string expected)
        => new(PermanentSettingKind.Guard, path, expected, $"changing {path} breaks something silently");

    private static PermanentSetting Immutable(string path, string expected)
        => new(PermanentSettingKind.Immutable, path, expected, $"{path} cannot be changed in place");

    private static IReadOnlyDictionary<string, string?> Observed(params (string Path, string? Value)[] values)
        => values.ToDictionary(pair => pair.Path, pair => pair.Value, StringComparer.Ordinal);

    // ---- outcome 1: absent ------------------------------------------------------------------------

    // Nothing there is the ordinary case and the one every other step in the engine already handles.
    [Fact]
    public void AnAbsentResourceIsCreated()
    {
        var verdict = PermanentResourceCheck.Evaluate(null, new[] { Key("properties.retentionInDays", "90") });

        Assert.Equal(PermanentResourceOutcome.Absent, verdict.Outcome);
        Assert.Empty(verdict.Divergences);
    }

    // ---- outcome 2: present and correct -----------------------------------------------------------

    // The common case on every run after the first. It must write nothing, which is why the outcome
    // is distinct from divergent rather than being "converge, but with an empty set".
    [Fact]
    public void AMatchingResourceIsUsedUnchanged()
    {
        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("location", Region), ("properties.features.disableLocalAuth", "false")),
            new[] { Immutable("location", Region), Guard("properties.features.disableLocalAuth", "false") });

        Assert.Equal(PermanentResourceOutcome.PresentAndCorrect, verdict.Outcome);
        Assert.Empty(verdict.Divergences);
    }

    // ARM is inconsistent about casing (a region comes back lowercase, a boolean "True" or "true"), so comparison must ignore case.
    [Theory]
    [InlineData("WestUS3", "westus3")] // a value in another case
    [InlineData(" false ", "false")] // padding around the value
    public void CasingAndPaddingAreNotDivergence(string observed, string expected)
    {
        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("location", observed)),
            new[] { Immutable("location", expected) });

        Assert.Equal(PermanentResourceOutcome.PresentAndCorrect, verdict.Outcome);
    }

    // ---- outcome 3: present and divergent ---------------------------------------------------------

    // Only a key setting is convergeable, because a key setting is one this engine deliberately owns.
    [Fact]
    public void ADivergentKeySettingIsConverged()
    {
        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("location", Region), ("properties.retentionInDays", "30")),
            new[] { Immutable("location", Region), Key("properties.retentionInDays", "90") });

        Assert.Equal(PermanentResourceOutcome.PresentAndDivergent, verdict.Outcome);

        var divergence = Assert.Single(verdict.Divergences);
        Assert.Equal("properties.retentionInDays", divergence.Setting.Path);
        Assert.Equal("30", divergence.Observed);
        Assert.True(divergence.Setting.IsConvergeable);
    }

    // The report names the value, not the count. "One setting diverged" sends a reader to the portal;
    // "retentionInDays is 30, expected 90" does not.
    [Fact]
    public void TheReportNamesWhatDiffersAndWhatWasExpected()
    {
        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("properties.retentionInDays", "30")),
            new[] { Key("properties.retentionInDays", "90") });

        string described = verdict.Describe();

        Assert.Contains("properties.retentionInDays", described);
        Assert.Contains("30", described);
        Assert.Contains("90", described);
    }

    // A deploy's failure is cut at 200 characters a link, so a long list's difference is said before anything the reader already has.
    [Theory]
    [InlineData("Query costs, Check costs, Read the test copy", "Query costs, Check costs", "activity.names has 1 not declared: Read the test copy (")] // one too many
    [InlineData("Query costs", "Query costs, Check costs", "activity.names lacks 1 declared: Check costs (")] // one missing, the observed no longer a list
    [InlineData("Query costs, Read costs", "Query costs, Check costs", "activity.names has 1 not declared: Read costs and lacks 1 declared: Check costs (")] // one renamed
    [InlineData("Check costs, Query costs", "Query costs, Check costs", "activity.names is Check costs, Query costs, expected Query costs, Check costs (")] // the same names in another order
    [InlineData(null, "Query costs, Check costs", "activity.names is unset, expected Query costs, Check costs (")] // nothing there to compare
    public void AListsDifferenceIsSaidFirst(string? observed, string expected, string begins)
    {
        var verdict = PermanentResourceCheck.Evaluate(Observed(("activity.names", observed)), new[] { Key("activity.names", expected) });

        Assert.StartsWith(begins, verdict.Describe(), StringComparison.Ordinal);
    }

    // ---- outcome 4: present and unconvergeable ----------------------------------------------------

    // A workspace cannot change region: location is required on Create Or Update and absent from the
    // Update body, and a cross-region move means a new workspace the data does not follow.
    [Fact]
    public void AnImmutableDifferenceIsUnconvergeable()
    {
        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("location", "eastus")),
            new[] { Immutable("location", Region) });

        Assert.Equal(PermanentResourceOutcome.PresentAndUnconvergeable, verdict.Outcome);
        Assert.Contains("eastus", verdict.Describe());
    }

    // A guard is checked and never written, so a changed guard cannot be converged by definition.
    // Writing it would make this engine the owner of a setting it deliberately does not set.
    [Fact]
    public void AViolatedGuardIsUnconvergeableRatherThanConverged()
    {
        var setting = Guard("properties.features.disableLocalAuth", "false");

        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("properties.features.disableLocalAuth", "true")),
            new[] { setting });

        Assert.Equal(PermanentResourceOutcome.PresentAndUnconvergeable, verdict.Outcome);
        Assert.False(setting.IsConvergeable);
    }

    // An unconvergeable difference beats a convergeable one: converging the key setting on a wrong-region workspace would leave the deployment pointed at it.
    [Fact]
    public void AnUnconvergeableDifferenceOutranksAConvergeableOne()
    {
        var verdict = PermanentResourceCheck.Evaluate(
            Observed(("location", "eastus"), ("properties.retentionInDays", "30")),
            new[] { Immutable("location", Region), Key("properties.retentionInDays", "90") });

        Assert.Equal(PermanentResourceOutcome.PresentAndUnconvergeable, verdict.Outcome);

        // And only the blocking difference is reported, so the message says what has to be fixed
        // rather than listing something that would have been fixed automatically.
        var divergence = Assert.Single(verdict.Divergences);
        Assert.Equal("location", divergence.Setting.Path);
    }

    // ---- the checked set is readable --------------------------------------------------------------

    // The whole set on one line, marked by kind, so the Deploy page can show what is checked and why.
    [Fact]
    public void TheCheckedSetIsPipeConcatenatedAndMarksGuards()
    {
        string described = PermanentResourceCheck.Describe(new[]
        {
            Guard("properties.features.disableLocalAuth", "false"),
            Immutable("location", Region)
        });

        Assert.Contains(" | ", described);
        Assert.Contains("guard properties.features.disableLocalAuth=false", described);
        Assert.Contains("immutable location=westus3", described);
    }

    // An empty set cannot report divergence, so an existing resource that declares nothing to check is used unchanged.
    [Fact]
    public void AnEmptyCheckedSetAlwaysReadsAsCorrect()
    {
        var verdict = PermanentResourceCheck.Evaluate(Observed(("location", "eastus")), Array.Empty<PermanentSetting>());

        Assert.Equal(PermanentResourceOutcome.PresentAndCorrect, verdict.Outcome);
    }

    // ---- reading the observed values --------------------------------------------------------------

    // A declared setting names its place in Azure's answer by a dotted path, so the readback must reach nested values or every setting reads as missing.
    [Fact]
    public void ADottedPathIsReadOutOfAnArmResponse()
    {
        using var document = JsonDocument.Parse(
            """{"location":"westus3","properties":{"features":{"disableLocalAuth":true},"retentionInDays":30}}""");

        Assert.Equal("westus3", PermanentResourceCheck.ReadPath(document.RootElement, "location"));
        Assert.Equal("True", PermanentResourceCheck.ReadPath(document.RootElement, "properties.features.disableLocalAuth"));
        Assert.Equal("30", PermanentResourceCheck.ReadPath(document.RootElement, "properties.retentionInDays"));
    }

    // Azure omits a feature nobody has set rather than returning it false, so the guard has to read its own expected value in that case.
    [Fact]
    public void AnAbsentPathFallsBackToWhatTheCallerSays()
    {
        using var document = JsonDocument.Parse("""{"location":"westus3","properties":{}}""");

        Assert.Null(PermanentResourceCheck.ReadPath(document.RootElement, "properties.features.disableLocalAuth"));

        Assert.Equal(
            "false",
            PermanentResourceCheck.ReadPath(document.RootElement, "properties.features.disableLocalAuth", whenAbsent: "false"));
    }

    // ---- the application registration is permanent ------------------------------------------------

    // The manifest spells the same name the code composes, through a token rather than a copy. A
    // second spelling of a name is how a deployment attaches to a resource nobody declared.
    [Fact]
    public void TheManifestSpellsTheRegistrationNameTheCodeComposes()
    {
        var context = DeployContexts.Create();

        Assert.Equal(
            context.ApplicationRegistrationName,
            DeployManifest.Resource("azure-application-registration", context).Name);
    }

    // ---- the registration exposes what the function app's Easy Auth validates ----------------------

    private const string RegistrationClientId = "11110001-0000-4000-8000-000000000001";

    private static JsonElement Application(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Scope => ApplicationApiExposure.ScopeId(RegistrationClientId);

    private static string Role => ApplicationApiExposure.InvokeRoleId(RegistrationClientId);

    private static string Exposed(string? preAuthorized = null, string? roles = null)
    {
        string desktop = ApplicationApiExposure.DesktopSignInClientId;
        preAuthorized ??= "[{\"appId\":\"" + desktop + "\",\"delegatedPermissionIds\":[\"" + Scope + "\"]}]";
        roles ??= "[{\"id\":\"" + Role + "\",\"value\":\"Functions.Invoke\"}]";

        return "{\"identifierUris\":[\"api://" + RegistrationClientId + "\"],"
            + "\"api\":{\"requestedAccessTokenVersion\":2,\"oauth2PermissionScopes\":[{\"id\":\"" + Scope + "\",\"value\":\"user_impersonation\"}],"
            + "\"preAuthorizedApplications\":" + preAuthorized + "},"
            + "\"appRoles\":" + roles + ","
            + "\"publicClient\":{\"redirectUris\":[\"https://claude.ai/api/mcp/auth_callback\",\"https://claude.com/api/mcp/auth_callback\"]}}";
    }

    // A registration exposing its URI, v2 tokens, the scope, the desktop's pre-authorization and the invoke role is left alone, so a rerun writes nothing.
    [Fact]
    public void AnExposedRegistrationIsNotPatched()
    {
        var application = Application(Exposed());

        Assert.Null(ApplicationApiExposure.Patch(application, RegistrationClientId));
        Assert.Empty(ApplicationApiExposure.Faults(application, RegistrationClientId));
    }

    // What is missing is added and nothing already there is dropped, because Graph replaces these properties whole.
    [Theory]
    [InlineData("""{}""", true)] // a fresh registration: no URI, no v2 tokens, no scope, no role
    [InlineData("""{"identifierUris":["api://other"],"api":{"requestedAccessTokenVersion":null,"oauth2PermissionScopes":[{"id":"x","value":"other"}]},"appRoles":[{"id":"y","value":"Other"}]}""", true)] // another URI, scope and role, all kept beside what is added
    [InlineData("""{"identifierUris":["api://11110001-0000-4000-8000-000000000001"],"api":{"requestedAccessTokenVersion":1}}""", false)] // the URI is there and the tokens are v1
    public void AnUnexposedRegistrationIsPatchedWithoutLosingWhatItHas(string json, bool patchesUris)
    {
        var application = Application(json);
        var patch = ApplicationApiExposure.Patch(application, RegistrationClientId);

        Assert.NotNull(patch);
        Assert.Equal(patchesUris, patch!.ContainsKey("identifierUris"));
        Assert.NotEmpty(ApplicationApiExposure.Faults(application, RegistrationClientId));

        if (patchesUris)
        {
            var uris = patch["identifierUris"]!.AsArray().Select(uri => (string?)uri).ToArray();
            Assert.Contains($"api://{RegistrationClientId}", uris);
            Assert.All(
                application.TryGetProperty("identifierUris", out var existing) ? existing.EnumerateArray().Select(uri => uri.GetString()) : Enumerable.Empty<string?>(),
                kept => Assert.Contains(kept, uris));
        }

        Assert.Equal(2, (int?)patch["api"]!["requestedAccessTokenVersion"]);

        var scopes = patch["api"]!["oauth2PermissionScopes"]!.AsArray().Select(scope => (string?)scope!["value"]).ToArray();
        Assert.Contains("user_impersonation", scopes);

        var roles = patch["appRoles"]!.AsArray().Select(role => (string?)role!["value"]).ToArray();
        Assert.Contains("Functions.Invoke", roles);

        if (json.Contains("\"other\"", StringComparison.Ordinal))
        {
            Assert.Contains("other", scopes);
            Assert.Contains("Other", roles);
        }
    }

    // Eve MCP's address is added as a second identifier URI beside api://, since Entra refuses Claude's sign-in when the resource it sends is not one of them.
    [Theory]
    [InlineData(false, true, "a registration exposing only api://")]
    [InlineData(true, false, "a registration already exposing eve MCP's address")]
    public void EveMcpsAddressIsExposedBesideTheApiUri(bool exposed, bool patched, string equivalenceClass)
    {
        const string mcp = "https://eveapim.azure-api.net/eve-mcp/mcp";
        string json = exposed
            ? Exposed().Replace("[\"api://" + RegistrationClientId + "\"]", "[\"api://" + RegistrationClientId + "\",\"" + mcp + "\"]", StringComparison.Ordinal)
            : Exposed();
        var patch = ApplicationApiExposure.Patch(Application(json), RegistrationClientId, mcp);

        Assert.True((patch is not null) == patched, equivalenceClass);
        Assert.True(ApplicationApiExposure.Faults(Application(json), RegistrationClientId, mcp).Count == (patched ? 1 : 0), equivalenceClass);
        if (patched)
            Assert.Equal(new[] { "api://" + RegistrationClientId, mcp }, patch!["identifierUris"]!.AsArray().Select(uri => (string?)uri).ToArray());
    }

    // Claude's connector redirects are added beside any already there, so the desktop's own redirects survive the write.
    [Theory]
    [InlineData("[]", 2, "a registration with no public client redirects")]
    [InlineData("[\"http://localhost\"]", 3, "a registration whose other redirect is kept")]
    [InlineData("[\"https://claude.ai/api/mcp/auth_callback\"]", 2, "a registration with one of Claude's two")]
    public void ClaudesConnectorRedirectsAreAddedWithoutLosingOthers(string redirects, int expected, string equivalenceClass)
    {
        string json = Exposed().Replace(
            "\"redirectUris\":[\"https://claude.ai/api/mcp/auth_callback\",\"https://claude.com/api/mcp/auth_callback\"]",
            "\"redirectUris\":" + redirects, StringComparison.Ordinal);
        var patch = ApplicationApiExposure.Patch(Application(json), RegistrationClientId)!;
        var uris = patch["publicClient"]!["redirectUris"]!.AsArray().Select(uri => (string?)uri).ToArray();

        Assert.True(uris.Length == expected, equivalenceClass);
        Assert.All(ApplicationApiExposure.ClaudeConnectorRedirectUris, uri => Assert.Contains(uri, uris));
        Assert.Equal(["publicClient"], patch.Select(pair => pair.Key).ToArray());
    }

    // Graph refuses to pre-authorize a scope the same write creates, so the first patch adds the scope and only the next one pre-authorizes it.
    [Fact]
    public void TheScopeIsPreAuthorizedOnlyOnceItExists()
    {
        var first = ApplicationApiExposure.Patch(Application("""{}"""), RegistrationClientId)!;
        Assert.Null(first["api"]!["preAuthorizedApplications"]);

        var second = ApplicationApiExposure.Patch(Application(Exposed(preAuthorized: "[]")), RegistrationClientId)!;
        var entry = Assert.Single(second["api"]!["preAuthorizedApplications"]!.AsArray())!;

        Assert.Equal(ApplicationApiExposure.DesktopSignInClientId, (string?)entry["appId"]);
        Assert.Equal(Scope, (string?)Assert.Single(entry["delegatedPermissionIds"]!.AsArray()));
        Assert.Single(second["api"]!["oauth2PermissionScopes"]!.AsArray());
    }

    // The role is assignable to people and to managed identities alike, because the function app checks one role for both.
    [Fact]
    public void TheInvokeRoleAdmitsPeopleAndApplications()
    {
        var patch = ApplicationApiExposure.Patch(Application(Exposed(roles: "[]")), RegistrationClientId)!;
        var role = Assert.Single(patch["appRoles"]!.AsArray())!;

        Assert.Equal(["appRoles"], patch.Select(pair => pair.Key).ToArray());
        Assert.Equal(Role, (string?)role["id"]);
        Assert.Equal(new[] { "User", "Application" }, role["allowedMemberTypes"]!.AsArray().Select(type => (string?)type).ToArray());
    }

    // The ids are derived from the client id, so a second run writes the same scope and role rather than a second of each.
    [Fact]
    public void TheScopeAndRoleIdsAreStablePerRegistration()
    {
        Assert.Equal(ApplicationApiExposure.ScopeId(RegistrationClientId), ApplicationApiExposure.ScopeId(RegistrationClientId));
        Assert.NotEqual(ApplicationApiExposure.ScopeId(RegistrationClientId), ApplicationApiExposure.InvokeRoleId(RegistrationClientId));
        Assert.NotEqual(ApplicationApiExposure.ScopeId(RegistrationClientId), ApplicationApiExposure.ScopeId("another-client"));
    }

    // Only a secret the deploy minted is the deploy's to delete; it labelled every one "{purpose} deploy".
    [Theory]
    [InlineData("eveappregistration deploy", true)] // labelled "{purpose} deploy", so the deploy minted it
    [InlineData("hand-made", false)] // a secret a person added is theirs
    [InlineData("deployment key", false)] // a label merely containing the word is not the deploy's
    public void OnlyTheSecretsTheDeployMintedAreItsToDelete(string label, bool minted)
    {
        var secret = Assert.Single(DeployAzureApplicationRegistration.Secrets(Application(
            "{\"passwordCredentials\":[{\"keyId\":\"k1\",\"displayName\":\"" + label + "\",\"endDateTime\":\"2027-10-18T00:00:00Z\"}]}")));

        Assert.Equal(minted, secret.MintedByDeploy);
    }

    // The manifest asks for v2 tokens, and the probe reads that path out of the Graph payload the step selects.
    [Fact]
    public void TheRegistrationDeclaresVersionTwoTokens()
    {
        var setting = Assert.Single(
            DeployManifest.SettingsFor("azure-application-registration", DeployContexts.Create()),
            candidate => candidate.Path == "api.requestedAccessTokenVersion");

        Assert.Equal(ApplicationApiExposure.AccessTokenVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), setting.Expected);
        Assert.Equal("2", PermanentResourceCheck.ReadPath(Application("""{"api":{"requestedAccessTokenVersion":2}}"""), setting.Path));
    }

    // ---- the probe leaves a trace, the routing is honest, and the log states no intent ----------

    // A badge with nothing behind it cannot be audited. The probe path must log, and the log line
    // must come from the evidence the probe recorded rather than from a sentence written beside it.
    [Fact]
    public void TheProbePathLogsWhatItDid()
    {
        var log = new maas.Diagnostics.AppLog();
        var entries = new List<maas.Diagnostics.LogEntry>();
        log.EntryAdded += (_, entry) => entries.Add(entry);
        DeployProbe.Narrate(log, "probe graph-schema: NOT DEPLOYED",
            DeployStepPresence.Missing("nodes").Showing("GET tables", "nodes absent"), priorDeployFailed: true);
        Assert.Equal("probe graph-schema: NOT DEPLOYED", entries[0].Message);
        Assert.Equal(maas.Data.LogLevels.Error, entries[0].Level);
        Assert.Equal(new[] { "  GET tables", "  nodes absent" }, entries.Skip(1).Select(entry => entry.Message).ToArray());
    }
}

// A replaced account goes whole and the one in use is never touched: a wrong name here deletes the model every memory is embedded with.
public sealed class RetireFoundryAccountsTests
{
    private const string Group = "/subscriptions/" + DeployContexts.SubscriptionId + "/resourceGroups/everg/providers/Microsoft.CognitiveServices/accounts/";

    // Azure as it answers here: a delete is taken with 202 and the thing stands for one read more, and an account holding anything refuses its own.
    private static (RecordingHandler Azure, HashSet<string> Standing) Azure(string[] ids, string? refused = null)
    {
        var standing = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        var leaving = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return (new RecordingHandler((request, _) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Delete)
            {
                if (path.EndsWith(refused ?? "?", StringComparison.Ordinal) || standing.Any(id => id.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
                    return RecordingHandler.Json(HttpStatusCode.Conflict, "{\"error\":{\"code\":\"CannotDeleteResource\",\"message\":\"nested resources exist\"}}");
                leaving.Add(path);
                return RecordingHandler.Json(HttpStatusCode.Accepted, "{}");
            }
            if (path.EndsWith("/roleAssignments", StringComparison.Ordinal) || path.EndsWith("/deployments", StringComparison.Ordinal) || path.EndsWith("/projects", StringComparison.Ordinal))
            {
                string scope = path.Split("/providers/Microsoft.Authorization/")[0];
                var held = standing.Where(id => id.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).Select(id => new { id, properties = new { scope } });
                // A list at an account also carries the roles inherited from the group above it.
                var above = path.EndsWith("/roleAssignments", StringComparison.Ordinal) ? new[] { new { id = "/inherited", properties = new { scope = "/subscriptions/s/resourceGroups/everg" } } } : [];
                return RecordingHandler.Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { value = held.Concat(above) }));
            }
            bool stands = standing.Contains(path);
            if (leaving.Remove(path))
                standing.Remove(path);
            return RecordingHandler.Json(stands ? HttpStatusCode.OK : HttpStatusCode.NotFound, "{}");
        }), standing);
    }

    private static string[] Whole(string account) =>
    [
        Group + account, $"{Group}{account}/deployments/text-embedding-3-large", $"{Group}{account}/projects/eveproj",
        $"{Group}{account}/providers/Microsoft.Authorization/roleAssignments/role-of-{account}"
    ];

    [Theory]
    [InlineData("evef,eveaif,eveif", "f", "evef", "both left, as on the live eve")]
    [InlineData("evef,eveif", "f", "evef", "a deploy stopped between the two")]
    [InlineData("evef", "f", "evef", "neither, as on a test copy and every deploy after")]
    [InlineData("eveaif,eveif", "if", "eveif", "an instance whose account in use bears a replaced one's name")]
    public async Task OnlyAReplacedAccountGoesAndItGoesWhole(string accounts, string inUse, string left, string equivalenceClass)
    {
        var (azure, standing) = Azure([.. accounts.Split(',').SelectMany(Whole)]);
        using var http = new HttpClient(azure);
        DeployArm.Drill.Value = (azure, new SkippingClock());
        var context = DeployContexts.Prod() with { FoundryAccountPrefix = inUse };
        async Task<DeployStepPresenceState> ProbeAsync() => RetireFoundryAccounts.WithoutStanding(
            DeployStepPresence.Exists("eveproj"), await RetireFoundryAccounts.ReadStandingAsync(http, context, CancellationToken.None)).State;

        Assert.True((await ProbeAsync()) == (accounts == left ? DeployStepPresenceState.Exists : DeployStepPresenceState.Differs), equivalenceClass);
        await RetireFoundryAccounts.RunAsync(http, context, new CapturingLog(), CancellationToken.None);

        Assert.True(standing.SetEquals(Whole(left)), $"{equivalenceClass}: {string.Join(", ", standing)}");
        Assert.DoesNotContain(azure.Requests, request => request.Method == HttpMethod.Delete && request.Uri.Contains("/inherited", StringComparison.Ordinal));
        Assert.Equal(DeployStepPresenceState.Exists, await ProbeAsync());
    }

    // A refused delete fails the row in Azure's own words and leaves the account, rather than a deploy saying it is gone.
    [Fact]
    public async Task ARefusedDeleteFailsInAzuresWords()
    {
        var (azure, standing) = Azure(Whole("eveaif"), refused: "/projects/eveproj");
        using var http = new HttpClient(azure);
        DeployArm.Drill.Value = (azure, new SkippingClock());

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => RetireFoundryAccounts.RunAsync(
            http, DeployContexts.Prod() with { FoundryAccountPrefix = "f" }, new CapturingLog(), CancellationToken.None));

        Assert.Contains("eveproj could not be deleted: 409", failed.Message, StringComparison.Ordinal);
        Assert.Contains(Group + "eveaif", standing);
    }
}

// A tenant-root policy silently rewrites publicNetworkAccess on the vault, so the waiver that holds it off is asserted here offline.
public sealed class PolicyExemptionTests
{
    private static DeployContext Context() => DeployContexts.Create();

    // What ARM hands back for an exemption that is exactly right.
    private static string ArmBody(string category = "Waiver", params string[] referenceIds)
    {
        string[] ids = referenceIds.Length == 0 ? ["KeyVaultPublicNetworkModify"] : referenceIds;

        return JsonSerializer.Serialize(new
        {
            id = "/subscriptions/x/resourceGroups/eve/providers/Microsoft.Authorization/policyExemptions/evepolicyexemption",
            name = "evepolicyexemption",
            properties = new
            {
                policyAssignmentId = "/providers/Microsoft.Management/managementGroups/root/providers/Microsoft.Authorization/policyAssignments/abc123",
                policyDefinitionReferenceIds = ids,
                exemptionCategory = category
            }
        });
    }

    // An exemption at the vault's own scope cannot exist before the vault does, so the resource group is the narrowest scope that can. What the vault
    // reopens is exactly its network guards, so the exemption cannot become a way to write any other setting.
    [Fact]
    public void A_held_exemption_reopens_only_the_vaults_network_guards()
    {
        var settings = DeployManifest.SettingsFor("azure-key-vault", Context());

        foreach (string path in DeployKeyVault.ReopenedUnderExemption)
        {
            var setting = Assert.Single(settings, declared => declared.Path == path);
            Assert.False(setting.IsConvergeable);
        }

        Assert.Equal(2, DeployKeyVault.ReopenedUnderExemption.Count);
    }

    // The Key Vault policy exemption covers the resource group alone, never the subscription.
    [Fact]
    public void The_exemption_is_scoped_to_the_resource_group()
    {
        var context = Context();
        string armId = DeployManifest.ArmIdFor(DeployKeyVault.ExemptionResourceId, context);

        Assert.Equal(
            $"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}"
            + "/providers/Microsoft.Authorization/policyExemptions/evepolicyexemption",
            armId);

        // Not scoped to the vault, which is the shape that cannot be created first.
        Assert.DoesNotContain("Microsoft.KeyVault", armId, StringComparison.Ordinal);
    }

    // The convention is {permanentPrefix} plus the resource type spelled out. A policy exemption is
    // covered by that rule without needing an exception, unlike the vault it protects.
    [Fact]
    public void The_exemption_is_named_by_the_standard_rather_than_by_hand()
    {
        var context = Context();

        Assert.Equal("evepolicyexemption", DeployKeyVault.ExemptionName(context));
        Assert.Equal($"{context.PermanentPrefix}policyexemption", DeployKeyVault.ExemptionName(context));

        // The manifest composes the same name from the same token, so the two cannot drift.
        Assert.EndsWith(
            "/policyExemptions/" + DeployKeyVault.ExemptionName(context),
            DeployManifest.ArmIdFor(DeployKeyVault.ExemptionResourceId, context),
            StringComparison.Ordinal);
    }

    // The observation map is the one place the whole checked set is spelled out, so a stale manifest
    // entry has to show up here as a missing key rather than as a null that reads as "unset".
    [Fact]
    public void The_exemption_observes_exactly_what_it_declares()
    {
        var declared = DeployManifest
            .SettingsFor(DeployKeyVault.ExemptionResourceId, Context())
            .Select(setting => setting.Path)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var observed = DeployKeyVault
            .ObserveExemption(ArmBody())
            .Keys
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(declared, observed);
    }

    // The Key Vault's exemption as Azure returns it matches what the manifest declares, so a correct vault is left alone.
    [Fact]
    public void A_correct_exemption_is_present_and_correct()
    {
        var verdict = PermanentResourceCheck.Evaluate(
            DeployKeyVault.ObserveExemption(ArmBody()),
            DeployManifest.SettingsFor(DeployKeyVault.ExemptionResourceId, Context()));

        Assert.Equal(PermanentResourceOutcome.PresentAndCorrect, verdict.Outcome);
    }

    // An exemption that has grown a second waiver is a bigger hole than the approved one, so the comparison sees the whole array.
    [Fact]
    public void A_second_waiver_reads_as_a_divergence_rather_than_a_match()
    {
        var settings = DeployManifest.SettingsFor(DeployKeyVault.ExemptionResourceId, Context());

        var observed = DeployKeyVault.ObserveExemption(
            ArmBody("Waiver", "KeyVaultPublicNetworkModify", "StorageAccountPublicNetworkModify"));

        Assert.Equal("KeyVaultPublicNetworkModify, StorageAccountPublicNetworkModify", observed["properties.policyDefinitionReferenceIds"]);
        Assert.NotEqual(PermanentResourceOutcome.PresentAndCorrect, PermanentResourceCheck.Evaluate(observed, settings).Outcome);
    }

    // An exemption with no reference ids waives the entire initiative for the resource group.
    [Fact]
    public void An_exemption_that_waives_the_whole_initiative_is_a_divergence()
    {
        string body = JsonSerializer.Serialize(new
        {
            properties = new { exemptionCategory = "Waiver" }
        });

        var observed = DeployKeyVault.ObserveExemption(body);

        Assert.Null(observed["properties.policyDefinitionReferenceIds"]);

        Assert.NotEqual(
            PermanentResourceOutcome.PresentAndCorrect,
            PermanentResourceCheck.Evaluate(observed, DeployManifest.SettingsFor(DeployKeyVault.ExemptionResourceId, Context())).Outcome);
    }

    // The category is checked so the claim cannot be upgraded to Mitigated, which nothing here justifies.
    [Fact]
    public void The_wrong_exemption_category_is_a_divergence()
    {
        var observed = DeployKeyVault.ObserveExemption(ArmBody("Mitigated"));

        Assert.NotEqual(
            PermanentResourceOutcome.PresentAndCorrect,
            PermanentResourceCheck.Evaluate(observed, DeployManifest.SettingsFor(DeployKeyVault.ExemptionResourceId, Context())).Outcome);
    }

    // ---- Eve Users, the group Eve MCP admits --------------------------------------------------------

    private static IReadOnlyList<DeployEveUsers.Person> Members(string json)
        => DeployEveUsers.People(System.Text.Json.JsonDocument.Parse(json).RootElement.Clone());

    // A declared address counts as a member by mail, sign-in name or other mail, case aside; the person deploying is checked by object id.
    [Theory]
    [InlineData("""{"value":[{"id":"g1","mail":"Alex@Contoso.com","userPrincipalName":"alex_contoso.com#EXT#@tenant.onmicrosoft.com"},{"id":"me"}]}""", 0, "a guest found by mail in another case, and you")]
    [InlineData("""{"value":[{"id":"g1","otherMails":["alex@contoso.com"]},{"id":"me"}]}""", 0, "a guest found only by other mail")]
    [InlineData("""{"value":[{"id":"me"}]}""", 1, "the declared guest is not a member yet")]
    [InlineData("""{"value":[{"id":"g1","mail":"alex@contoso.com"}]}""", 1, "you are not a member yet")]
    [InlineData("""{"value":[]}""", 2, "a new, empty group")]
    public void EveUsersNamesWhoIsNotYetAMember(string members, int missing, string equivalenceClass)
    {
        var result = DeployEveUsers.MissingMembers(["alex@contoso.com"], Members(members), "me");
        Assert.True(result.Count == missing, $"{equivalenceClass}: {string.Join(", ", result)}");
    }

    // Locked down: a member neither declared, nor made for this group by add_user, nor deploying is taken out. The mark names the group, so a person a test
    // copy made is nobody here, and any other worker type is no mark.
    [Theory]
    [InlineData("""{"value":[{"id":"g1","mail":"alex@contoso.com"},{"id":"me"}]}""", 0, "only the declared and you")]
    [InlineData("""{"value":[{"id":"g1","mail":"alex@contoso.com"},{"id":"x","mail":"someone@example.org"}]}""", 1, "one member nobody declared")]
    [InlineData("""{"value":[{"id":"x","userPrincipalName":"alex-phone@contoso.com","employeeType":"eveusers"}]}""", 0, "one add_user made for this group")]
    [InlineData("""{"value":[{"id":"x","userPrincipalName":"alex-phone@contoso.com","employeeType":"evetestusers"}]}""", 1, "one made for a test copy's group")]
    [InlineData("""{"value":[{"id":"x","mail":"someone@example.org","employeeType":"Employee"}]}""", 1, "one whose worker type somebody else wrote")]
    public void EveUsersTakesOutWhoeverTheManifestDoesNotDeclare(string members, int extras, string equivalenceClass)
        => Assert.True(DeployEveUsers.UndeclaredMembers(["alex@contoso.com"], Members(members), "me", "eveusers").Count == extras, equivalenceClass);

    // Whoever stays in for add_user's mark alone is named at every run, so one nobody remembers is seen; the declared and the person deploying are not.
    [Fact]
    public void EveUsersNamesWhoStaysForTheMarkAlone()
        => Assert.Equal("x", Assert.Single(DeployEveUsers.KeptByMark(["alex@contoso.com"], Members("""{"value":[{"id":"g1","mail":"alex@contoso.com","employeeType":"eveusers"},{"id":"me","employeeType":"eveusers"},{"id":"y","employeeType":"evetestusers"},{"id":"x","employeeType":"eveusers"}]}"""), "me", "eveusers")).Id);

    // A clone with no local settings file declares nobody, and that must not empty the group of the people already in it.
    [Fact]
    public void EveUsersTakesNobodyOutWhenNobodyIsDeclared()
        => Assert.Empty(DeployEveUsers.UndeclaredMembers([], Members("""{"value":[{"id":"g1","mail":"alex@contoso.com"},{"id":"me"}]}"""), "me", "eveusers"));

    // list_users marks who is asking, gives a person with no name an empty one rather than leaving them out, and carries nothing anybody said.
    [Fact]
    public async Task ListUsersSaysWhoUsedEveAndWhenAndNothingTheySaid()
    {
        string? asked = null;
        var users = new maas.Data.ListUsers((query, _) =>
        {
            asked = query;
            return Task.FromResult(maas.Data.KustoTable.Read("""
                [{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"UserId"},{"ColumnName":"Name"},{"ColumnName":"FirstUsed"},{"ColumnName":"LastUsed"},{"ColumnName":"Channel"},{"ColumnName":"Transcripts"}],
                "Rows":[["p1","Alex Doe","2026-12-01T00:00:00Z","2026-12-24T00:00:00Z","claude",12],["p2",null,"2026-12-02T00:00:00Z","2026-12-03T00:00:00Z","",1]]}]
                """));
        });

        var answer = await users.ListAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "p1" }, CancellationToken.None);

        var rows = answer!["users"]!.AsArray();
        Assert.Equal([true, false], rows.Select(row => (bool)row!["asking"]!));
        Assert.Equal(["Alex Doe", ""], rows.Select(row => (string?)row!["name"]));
        Assert.Equal(["userId", "name", "asking", "firstUsed", "lastUsed", "channel", "transcripts"], rows[0]!.AsObject().Select(field => field.Key));
        Assert.Equal(12, (int)rows[0]!["transcripts"]!);
        Assert.Contains("not(Person startswith", asked, StringComparison.Ordinal);
    }

    // add_user takes only a name Entra can make an address of, lowercased, and refuses anything that could reach the filter or the address.
    [Theory]
    [InlineData("alex-phone", "alex-phone", "a plain name")]
    [InlineData("  Alex.Doe ", "alex.doe", "spaces trimmed and capitals lowered")]
    [InlineData("alex@contoso.com", null, "an address rather than a name")]
    [InlineData("o'brien", null, "a quote, which would reach Graph's filter")]
    [InlineData("", null, "nothing given")]
    public void AddUserTakesOnlyANameEntraCanAddress(string given, string? expected, string equivalenceClass)
        => Assert.True(maas.Data.AddUser.AccountName(given) == expected, equivalenceClass);

    // Eve Users is named for the instance as the function app is, so the test copy's add_user never adds to prod's group.
    [Theory]
    [InlineData("evefunc", "eveusers", "prod")]
    [InlineData("evetestfunc", "evetestusers", "the test copy")]
    [InlineData("func", null, "no prefix")]
    [InlineData(null, null, "not running in Azure")]
    public void AddUserNamesTheInstancesEveUsers(string? siteName, string? expected, string equivalenceClass)
        => Assert.True(maas.Data.AddUser.GroupName(siteName) == expected, equivalenceClass);

    // The account is made at the tenant's default domain, enabled, and must change its one-time password at first sign-in.
    [Fact]
    public void AddUserMakesTheAccountAtTheDefaultDomainWithAPasswordToChange()
    {
        using var organization = System.Text.Json.JsonDocument.Parse("""{"value":[{"verifiedDomains":[{"name":"contoso.com","isDefault":false},{"name":"contoso.onmicrosoft.com","isDefault":true}]}]}""");
        string domain = Assert.IsType<string>(maas.Data.AddUser.DefaultDomain(organization.RootElement));
        var body = maas.Data.AddUser.UserBody("alex-phone", "Alex Doe", domain, maas.Data.AddUser.OneTimePassword(), "eveusers");
        Assert.Equal("alex-phone@contoso.onmicrosoft.com", body["userPrincipalName"]!.GetValue<string>());
        Assert.Equal("eveusers", Assert.Single(Members($$"""{"value":[{"id":"x","employeeType":{{body["employeeType"]!.ToJsonString()}}}]}""")).MadeFor);
        Assert.True(body["passwordProfile"]!["forceChangePasswordNextSignIn"]!.GetValue<bool>());
        Assert.Equal(16, body["passwordProfile"]!["password"]!.GetValue<string>().Length);
    }

    // add_user asks Entra only to make the account and to put it in the one group, so its identity needs no permission to read the directory; and a
    // group that refuses it never costs the caller the password of an account already made. Logs say who added which account, and never the password.
    [Theory]
    [InlineData(201, 204, true, true, "both allowed")]
    [InlineData(201, 403, true, false, "the group refuses her, so the account stands outside it")]
    [InlineData(403, 204, false, false, "making accounts is not granted")]
    public async System.Threading.Tasks.Task AddUserMakesAndAddsAndReadsNothing(int makes, int adds, bool answers, bool inGroup, string equivalenceClass)
    {
        var asked = new List<string>();
        using var http = new System.Net.Http.HttpClient(new ScriptedHandler(request =>
        {
            asked.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            bool making = request.RequestUri.AbsolutePath.EndsWith("/users", StringComparison.Ordinal);
            return System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage((System.Net.HttpStatusCode)(making ? makes : adds))
            {
                Content = new System.Net.Http.StringContent(making ? """{"id":"new-person"}""" : string.Empty)
            });
        }));
        var logged = new List<string>();
        var addUser = new maas.Data.AddUser(_ => System.Threading.Tasks.Task.FromResult("token"), http, "evetestfunc", "contoso.onmicrosoft.com", "group-id", logged.Add);
        var body = new System.Text.Json.Nodes.JsonObject { ["name"] = "alex-phone", ["userId"] = "test-person" };

        if (!answers)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => addUser.RunAsync(body, default));
            Assert.True(refused.Message == maas.Data.AddUser.NotGranted, equivalenceClass);
            Assert.Equal(["POST /v1.0/users"], asked);
            Assert.Empty(logged);
            return;
        }

        var answer = (await addUser.RunAsync(body, default))!;
        Assert.True(answer["inGroup"]!.GetValue<bool>() == inGroup, equivalenceClass);
        Assert.Equal(16, answer["oneTimePassword"]!.GetValue<string>().Length);
        Assert.Equal([$"add_user: test-person added the account new-person, {(inGroup ? "in" : "not in")} evetestusers"], logged);
        Assert.Equal(!inGroup, answer["note"]!.GetValue<string>().Contains(maas.Data.AddUser.NotOwner, StringComparison.Ordinal));
        Assert.Equal(["POST /v1.0/users", "POST /v1.0/groups/group-id/members/$ref"], asked);
    }

    // Before a deploy has handed over the domain and the group, nothing is asked of Entra, since an account made then could be put nowhere.
    [Theory]
    [InlineData(null, "group-id", "no domain yet")]
    [InlineData("contoso.onmicrosoft.com", null, "no group yet")]
    public async System.Threading.Tasks.Task AddUserMakesNobodyBeforeItKnowsWhere(string? domain, string? groupId, string equivalenceClass)
    {
        using var http = new System.Net.Http.HttpClient(new ScriptedHandler(_ => throw new Xunit.Sdk.XunitException(equivalenceClass)));
        var addUser = new maas.Data.AddUser(_ => System.Threading.Tasks.Task.FromResult("token"), http, "evetestfunc", domain, groupId);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => addUser.RunAsync(new System.Text.Json.Nodes.JsonObject { ["name"] = "alex-phone" }, default));
        Assert.True(refused.Message == maas.Data.AddUser.NotDeployed, equivalenceClass);
    }

    // An account the manifest marks create is made in this tenant under its name, must change its password at first sign-in, and its password is never repeated.
    [Fact]
    public void EveUsersCreatesTheAccountsMarkedCreateWithAPasswordNobodyIsShown()
    {
        var declared = (System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse("""[{"email":"admin@contoso.com"},{"email":"adoe@contoso.com","displayName":"Alex Doe","create":true}]""")!;
        var creatable = Assert.Single(DeployManifest.MembersToCreate(declared));
        string password = DeployEveUsers.UnknownPassword();
        var body = DeployEveUsers.UserBody(creatable.Email, creatable.DisplayName, password);
        var profile = (Dictionary<string, object>)body["passwordProfile"];

        Assert.Equal(("adoe@contoso.com", "Alex Doe"), creatable);
        Assert.Equal("adoe", body["mailNickname"]);
        Assert.Equal(true, profile["forceChangePasswordNextSignIn"]);
        Assert.True(password.Length >= 16 && password != DeployEveUsers.UnknownPassword());
        Assert.DoesNotContain(password, DeployEveUsers.HowToSignIn(creatable.Email), StringComparison.Ordinal);
        Assert.Contains("Reset password", DeployEveUsers.HowToSignIn(creatable.Email), StringComparison.Ordinal);
    }

    // A member's last sign-in says what Entra answered and names the Conditional Access policy that refused it, so Deploy shows why someone cannot get in.
    [Theory]
    [InlineData("""{"value":[{"createdDateTime":"t","appDisplayName":"Microsoft Azure CLI","status":{"errorCode":53003,"failureReason":"Blocked."},"conditionalAccessStatus":"failure","appliedConditionalAccessPolicies":[{"displayName":"Require compliant device","result":"failure"},{"displayName":"MFA","result":"success"}]}]}""", "failed with 53003, Blocked; refused by Conditional Access policy Require compliant device", "refused by one policy while another passed")]
    [InlineData("""{"value":[{"createdDateTime":"t","appDisplayName":"Eve","status":{"errorCode":50126,"failureReason":"Invalid password."},"conditionalAccessStatus":"notApplied"}]}""", "failed with 50126, Invalid password; Conditional Access notApplied", "a failure Conditional Access had no part in")]
    [InlineData("""{"value":[{"createdDateTime":"t","appDisplayName":"Eve","status":{"errorCode":0},"conditionalAccessStatus":"success"}]}""", "succeeded; Conditional Access success", "a sign-in that worked")]
    public void EveUsersSaysWhyAMembersLastSignInFailed(string page, string expected, string equivalenceClass)
        => Assert.True(DeployEveUsers.LastSignIn(System.Text.Json.JsonDocument.Parse(page).RootElement)!.EndsWith(expected, StringComparison.Ordinal), equivalenceClass);

    // Nobody has signed in yet, which the row says in words rather than as an empty line.
    [Fact]
    public void EveUsersHasNoLastSignInForSomeoneWhoNeverSignedIn()
        => Assert.Null(DeployEveUsers.LastSignIn(System.Text.Json.JsonDocument.Parse("""{"value":[]}""").RootElement));

    // An enabled policy reads as who it covers, who it leaves out and what it demands; a disabled one is not listed, since it refuses nobody.
    [Fact]
    public void EveUsersListsOnlyTheConditionalAccessPoliciesThatAreOn()
    {
        var lines = DeployEveUsers.ConditionalAccessPolicies(System.Text.Json.JsonDocument.Parse("""{"value":[{"displayName":"Require MFA","state":"enabled","conditions":{"users":{"includeUsers":["All"],"excludeUsers":["u1"]}},"grantControls":{"operator":"OR","builtInControls":["mfa","compliantDevice"]}},{"displayName":"Off","state":"disabled"}]}""").RootElement);

        Assert.Equal("Require MFA (enabled): covers users All; leaves out users u1; demands mfa OR compliantDevice", Assert.Single(lines));
    }

    // You are added as the deployer and again as the declared admin address; Graph answers 400 to the second, so one account is added once.
    [Fact]
    public void EveUsersAddsEachAccountOnce()
    {
        var once = DeployEveUsers.OncePerAccount([("you", "me"), ("admin@contoso.com", "ME"), ("adoe@contoso.com", "r1")]);

        Assert.Equal(new[] { "me", "r1" }, once.Select(item => item.ObjectId).ToArray());
    }

    // Only a security group reaches a token's groups claim, so the group is created security-enabled and not mail-enabled.
    [Fact]
    public void EveUsersIsCreatedAsASecurityGroup()
    {
        var body = DeployEveUsers.GroupBody(DeployContexts.Create());

        Assert.Equal(true, body["securityEnabled"]);
        Assert.Equal(false, body["mailEnabled"]);
        Assert.Equal(DeployEveUsers.Name(DeployContexts.Create()), body["displayName"]);
    }

    // Members are people, so the tracked manifest names none and the local settings file lists them; a declared person Entra does not hold fails the row
    // with where to create them.
    [Fact]
    public void EveUsersHoldsOnlyTheAccountsTheLocalSettingsName()
    {
        Assert.Empty(DeployManifest.MembersFor(DeployEveUsers.StepId));
        Assert.Equal(new[] { "admin@contoso.com" }, DeployManifest.Members((System.Text.Json.Nodes.JsonArray)System.Text.Json.Nodes.JsonNode.Parse("""[{"email":" admin@contoso.com "},{"email":""}]""")!));
        string refused = DeployEveUsers.NotInTenant(["adoe@contoso.com"]);

        Assert.Contains("adoe@contoso.com is not in the tenant", refused, StringComparison.Ordinal);
        Assert.Contains("Create new user", refused, StringComparison.Ordinal);
        Assert.Equal("https://graph.microsoft.com/v1.0/directoryObjects/g1", DeployEveUsers.MemberReference("g1")["@odata.id"]);
    }

    // Without asking for security groups, Entra puts no groups claim in Eve's tokens, and Eve MCP would refuse everyone.
    [Fact]
    public void TheRegistrationAsksForSecurityGroupsInItsTokens()
        => Assert.Equal("SecurityGroup", DeployManifest.DeclaredValue("azure-application-registration", "groupMembershipClaims"));
}
