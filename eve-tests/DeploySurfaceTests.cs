using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using maas.Providers;
using maas.Deploy;
using maas.Test;
using Xunit;

namespace maas.Tests;

public class DeploySurfaceTests
{
    // A seed is counted before it runs, so one whose rows are all in place is skipped rather than throttled.
    [Theory]
    [InlineData(".set-or-append Settings <| datatable(Name:string)[\"a\"] | where Name !in (Settings | project Name)", "datatable(Name:string)[\"a\"] | where Name !in (Settings | project Name)")] // a plain seed: its query is counted
    [InlineData(".set-or-append async Turns <| Exchanges | take 1", null)] // an async seed returns at once, so it is not counted
    [InlineData(".create-or-alter function fnParse() { print 1 }", null)] // any other command runs as it is
    [InlineData(".set-or-append Settings", null)] // no query to count
    public void ASeedQueryIsWhatTheSeedWouldAdd(string command, string? expected) =>
        Assert.Equal(expected, DataExplorerClient.SeedQuery(command));

    // Only convergeable settings: identity.type and virtualNetworkSubnetId are not, because changing them revokes grants or restarts the app. The site
    // patch writes httpsOnly alone; every other is Easy Auth's, written by its own PUT and read back.
    [Fact]
    public void TheCallHandlerWritesOnlyTheSettingsItIsAllowedTo()
    {
        var settings = DeployManifest.SettingsFor("azure-call-handler", DeployContexts.Create());

        var sitePatch = Assert.Single(settings, setting => setting.IsConvergeable && !FunctionAppAuthentication.OwnsManifestPath(setting.Path));
        Assert.Equal("properties.httpsOnly", sitePatch.Path);
        Assert.Equal(PermanentSettingKind.Key, sitePatch.Kind);

        Assert.All(
            settings.Where(setting => FunctionAppAuthentication.OwnsManifestPath(setting.Path)),
            setting => Assert.True(setting.IsConvergeable, $"{setting.Path} is written by the Easy Auth PUT, so it must be declared convergeable."));
    }

    // ---- Easy Auth in front of the model functions, and the allow-list behind it ------------------

    private const string Tenant = "00000000-0000-0000-0000-000000000001";
    private const string ClientId = "11110001-0000-4000-8000-000000000001";

    private static System.Text.Json.JsonElement ReadBack(System.Text.Json.Nodes.JsonObject body)
        => System.Text.Json.JsonDocument.Parse(body.ToJsonString()).RootElement.Clone();

    // What the step writes is what the comparison accepts, so a run that wrote it and read it back unchanged is validated.
    [Fact]
    public void TheWrittenConfigurationReadsBackAsValidating()
        => Assert.Empty(FunctionAppAuthentication.Differences(ReadBack(FunctionAppAuthentication.Body(Tenant, ClientId)), Tenant, ClientId));

    // Every manifest-declared authsettingsV2 value is the one the body sends, so the probe and the writer cannot disagree.
    [Fact]
    public void TheManifestDeclaresWhatTheBodySends()
    {
        var context = DeployContexts.Create();
        var declared = DeployManifest.SettingsFor("azure-call-handler", context)
            .Where(setting => FunctionAppAuthentication.OwnsManifestPath(setting.Path))
            .ToArray();

        var observed = FunctionAppAuthentication.Observe(
            declared.Select(setting => setting.Path),
            ReadBack(FunctionAppAuthentication.Body(Tenant, ClientId)));

        Assert.NotEmpty(declared);
        Assert.Equal(PermanentResourceOutcome.PresentAndCorrect, PermanentResourceCheck.Evaluate(observed, declared).Outcome);
    }

    // Each way the platform can hold something other than what was written is a difference, and so withholds the allow-list.
    [Theory]
    [InlineData("platform", "enabled", "false", "platform.enabled")] // Easy Auth switched off: the principal header could be forged
    [InlineData("identityProviders.azureActiveDirectory.registration", "clientId", "11111111-1111-1111-1111-111111111111", "registration.clientId")] // tokens for another application
    [InlineData("identityProviders.azureActiveDirectory.registration", "openIdIssuer", "https://sts.windows.net/00000000-0000-0000-0000-000000000001/", "openIdIssuer")] // the v1 issuer, which a v2 token does not match
    [InlineData("globalValidation", "unauthenticatedClientAction", "RedirectToLoginPage", "unauthenticatedClientAction")] // a program cannot follow a login redirect
    [InlineData("globalValidation", "requireAuthentication", "false", "requireAuthentication")] // a request without a token would reach the functions
    public void AConfigurationThatDiffersIsNotValidating(string objectPath, string property, string value, string named)
    {
        var body = FunctionAppAuthentication.Body(Tenant, ClientId);
        var target = objectPath.Split('.').Aggregate((System.Text.Json.Nodes.JsonNode)body["properties"]!, (node, segment) => node[segment]!);

        target[property] = value switch
        {
            "true" => (System.Text.Json.Nodes.JsonNode)true,
            "false" => (System.Text.Json.Nodes.JsonNode)false,
            _ => (System.Text.Json.Nodes.JsonNode)value
        };

        var differences = FunctionAppAuthentication.Differences(ReadBack(body), Tenant, ClientId);

        Assert.Contains(differences, difference => difference.Contains(named, StringComparison.Ordinal));
    }

    // An audience list missing api://{clientId} refuses tokens asked for the application ID URI, which is the scope every caller asks for.
    [Fact]
    public void AnAudienceListWithoutTheApplicationIdUriIsNotValidating()
    {
        var body = FunctionAppAuthentication.Body(Tenant, ClientId);
        body["properties"]!["identityProviders"]!["azureActiveDirectory"]!["validation"]!["allowedAudiences"] = new System.Text.Json.Nodes.JsonArray(ClientId);

        Assert.Contains(
            FunctionAppAuthentication.Differences(ReadBack(body), Tenant, ClientId),
            difference => difference.Contains("allowedAudiences", StringComparison.Ordinal));
    }

    // Azure answers 403 to every token when the policy is absent or names client applications, so both are differences; the written body has neither.
    [Theory]
    [InlineData(null, "is unset")] // the policy left out, which Azure reads as no client allowed
    [InlineData("[]", "allowedApplications")] // the portal's "specific client applications" with none listed
    [InlineData("[\"04b07795-8ddb-461a-bbee-02f9e1bf7b46\"]", "allowedApplications")] // a list, which the role check makes redundant
    public void AClientApplicationRestrictionIsNotValidating(string? allowedApplications, string named)
    {
        var body = FunctionAppAuthentication.Body(Tenant, ClientId);
        var validation = body["properties"]!["identityProviders"]!["azureActiveDirectory"]!["validation"]!.AsObject();

        if (allowedApplications is null)
            validation.Remove("defaultAuthorizationPolicy");
        else
            validation["defaultAuthorizationPolicy"]!["allowedApplications"] = System.Text.Json.Nodes.JsonNode.Parse(allowedApplications);

        Assert.Contains(
            FunctionAppAuthentication.Differences(ReadBack(body), Tenant, ClientId),
            difference => difference.Contains("defaultAuthorizationPolicy", StringComparison.Ordinal) && difference.Contains(named, StringComparison.Ordinal));
    }

    // Nothing read back is not a configuration that happens to be empty; it is no evidence that Easy Auth is on.
    [Fact]
    public void NoReadBackIsNotValidating()
        => Assert.NotEmpty(FunctionAppAuthentication.Differences(null, Tenant, ClientId));

    // THE SECURITY INVARIANT: the caller role is written only once the read-back proved Easy Auth on, and no other setting is held back with it.
    [Theory]
    [InlineData(FunctionAppSettingNames.CallerRole, false, false)] // Easy Auth not confirmed: the role would be checked against a forgeable header
    [InlineData(FunctionAppSettingNames.CallerRole, true, true)] // Easy Auth confirmed: the role may be written
    [InlineData("maas_caller_role", false, false)] // App Service setting names are case-insensitive, so neither is this spelling
    [InlineData(FunctionAppSettingNames.KustoQueryUri, false, true)] // any other setting is no grant of trust, so it is written either way
    public void TheCallerRoleIsWrittenOnlyBehindEasyAuth(string settingName, bool authenticationValidated, bool mayWrite)
        => Assert.Equal(mayWrite, FunctionAppCallers.MayWrite(settingName, authenticationValidated));

    // ---- the function app holds only declared settings ----------------------------------------------

    // A setting no deploy step declares is removed, unless Azure writes it itself.
    [Theory]
    [InlineData("ACS_ENDPOINT", true)] // left from the telephone: nothing declares it
    [InlineData("FUNCTIONS_EXTENSION_VERSION", true)] // under a platform prefix, and unsupported on Flex Consumption
    [InlineData("functions_extension_version", true)] // the same name in another case
    [InlineData("WEBSITE_AUTH_ENABLED", false)] // App Service writes WEBSITE_ settings
    [InlineData("APPSETTING_WEBSITE_SITE_NAME", false)] // App Service mirrors settings under APPSETTING_
    [InlineData("AzureWebJobsStorage", false)] // the host's storage, in any spelling
    [InlineData("FUNCTIONS_WORKER_RUNTIME", false)] // the Functions host's, other than the one unsupported name
    [InlineData("SCM_DO_BUILD_DURING_DEPLOYMENT", false)] // the deployment service's
    [InlineData("APPLICATIONINSIGHTS_CONNECTION_STRING", false)] // Application Insights, linked by the portal
    [InlineData("APPINSIGHTS_INSTRUMENTATIONKEY", false)] // Application Insights' older key
    [InlineData("DEPLOYMENT_STORAGE_CONNECTION_STRING", false)] // Flex Consumption's deployment storage
    [InlineData("MICROSOFT_PROVIDER_AUTHENTICATION_SECRET", false)] // Easy Auth's Microsoft client secret
    [InlineData(FunctionAppSettingNames.CallerRole, false)] // declared by this step
    [InlineData("maas_kusto_query_uri", false)] // declared, held in another case
    [InlineData("MAAS_CALL_HANDLER_SOURCE", false)] // declared by Call Handler Code
    public void AnUndeclaredSettingIsRemovedUnlessAzureWritesIt(string name, bool removed)
    {
        var toRemove = FunctionAppSettingRemoval.NamesToRemove([name], FunctionAppSettingRemoval.DeclaredSettingNames);

        Assert.Equal(removed, toRemove.Contains(name));
    }

    // Every setting the function app's code reads is declared, so the reconcile never removes what a function needs; one case, since every
    // name is the same class and a failure names the one removed.
    [Fact]
    public void NoSettingTheFunctionsReadIsRemoved()
        => Assert.Empty(FunctionAppSettingRemoval.NamesToRemove(
        [
            maas.Functions.FunctionSettings.KustoQueryUriSetting, maas.Functions.FunctionSettings.KustoDatabaseSetting, maas.Functions.FunctionSettings.KeyVaultUriSetting,
            maas.Functions.FunctionSettings.AnthropicSecretNameSetting, maas.Functions.FunctionSettings.EventHubNamespaceSetting, maas.Data.SendEvent.RecordsHubSetting,
            maas.Functions.FunctionSettings.CallerRoleSetting, maas.Functions.FunctionSettings.DataExplorerClusterIdSetting, maas.Functions.FunctionSettings.BaselineModelSetting,
            maas.Functions.FunctionSettings.RestateModelSetting, maas.Functions.FunctionSettings.SummarizeModelSetting, maas.Functions.FunctionSettings.CallHandlerSourceSetting
        ], FunctionAppSettingRemoval.DeclaredSettingNames));

    // ---- every grant is a Role Assignment row ------------------------------------------------------------

    // A row's id comes from its grantee and resource, and the manifest titles that id, so grantedBy names the row a person sees;
    // the Name column says both, because three grants on Key Vault read the same when it said the resource alone.
    [Theory]
    [InlineData("You", "Key Vault", "role-assignment-you-key-vault", "Role Assignment You Key Vault", "You on Key Vault")] // you, on a resource
    [InlineData("Call Handler", "Data Explorer", "role-assignment-call-handler-data-explorer", "Role Assignment Call Handler Data Explorer", "Call Handler on Data Explorer")] // a managed identity, on a two-word resource
    public void ARoleAssignmentRowIsNamedForItsGranteeAndResource(string grantee, string resource, string id, string title, string name)
    {
        var who = grantee == "You" ? RoleAssignmentGrantee.SignedInUser(() => null) : RoleAssignmentGrantee.CallHandler;
        var row = new DeployRoleAssignment(_ => null!, who, resource);

        Assert.Equal(id, row.Id);
        Assert.Equal(title, DeployManifest.Step(id).Title);
        Assert.Equal(name, row.ExpectedName(DeployContexts.Create()));
    }

    // The GitHub deploy identity trusts the branch GitHub names in its token, read from the clone's origin so no account is written into a file.
    [Theory]
    [InlineData("https://github.com/owner/repo.git", "owner/repo")] // https with .git
    [InlineData("git@github.com:owner/repo.git", "owner/repo")] // ssh, whose user git is no person, audit-fixture
    [InlineData("https://github.com/owner/repo", "owner/repo")] // https without .git
    [InlineData("https://dev.azure.com/owner/project/_git/repo", null)] // not GitHub
    public void TheGitHubDeployIdentityTrustsTheCloneOriginsRepository(string url, string? repository)
    {
        string config = "[core]\n\tbare = false\n[remote \"upstream\"]\n\turl = https://github.com/other/fork.git\n[remote \"origin\"]\n\turl = " + url + "\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n";

        Assert.Equal(repository, DeployGitHubDeployIdentity.RepositoryFromRemote(DeployGitHubDeployIdentity.RemoteInConfig(config)));
    }

    // GitHub names the repository in its token by each name and its immutable id, so the subject is built from the ids GitHub reports.
    [Fact]
    public void TheGitHubDeployIdentityTrustsTheSubjectWithIds()
        => Assert.Equal("repo:owner@456/repo@123:ref:refs/heads/main",
            DeployGitHubDeployIdentity.SubjectFromRepositoryJson("owner/repo", """{"id":123,"name":"repo","owner":{"login":"owner","id":456}}"""));

    // Each person run is a new process, so the subject is kept on disk for a day and used past that only when GitHub cannot be read.
    [Theory]
    [InlineData("repo:owner@456/repo@123:ref:refs/heads/main", 1, true, "repo:owner@456/repo@123:ref:refs/heads/main")]  // fresh, used
    [InlineData("repo:owner@456/repo@123:ref:refs/heads/main", 25, true, null)]                                         // a day old, read again
    [InlineData("repo:owner@456/repo@123:ref:refs/heads/main", 25, false, "repo:owner@456/repo@123:ref:refs/heads/main")] // a day old, GitHub refused
    [InlineData("repo:other@456/fork@123:ref:refs/heads/main", 1, true, null)]                                          // another repository's
    [InlineData("", 1, false, null)]                                                                                     // nothing kept
    public void TheGitHubDeployIdentityKeepsItsSubjectForADay(string text, int hoursOld, bool requireFresh, string? expected)
    {
        var now = new DateTime(2026, 12, 22, 20, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, DeployGitHubDeployIdentity.KeptSubject(text, "owner/repo", now.AddHours(-hoursOld), now, requireFresh));
    }

    // A third name on the live identity signs somebody outside in with the live eve's rights, and nothing said so while the row asked only for these two.
    [Theory]
    [InlineData("""{"value":[{"name":"other",%M},{"name":"names",%T}]}""", 200, true, "trusts main and test and nobody else", "main and test, whatever each credential is named")]
    [InlineData("""{"value":[{%M},{%T},{"properties":{"issuer":"https://token.actions.githubusercontent.com","subject":"repo:x@3/y@4:ref:refs/heads/main"}}]}""", 200, false, "trusts repo:x@3/y@4:ref:refs/heads/main", "another repository beside them")]
    [InlineData("""{"value":[{%M},{%T},{"properties":{"issuer":"https://elsewhere.example","subject":"repo:o@1/r@2:ref:refs/heads/main"}}]}""", 200, false, "from https://elsewhere.example", "main's own subject from another issuer")]
    [InlineData("""{"value":[{%M},{%T},{"properties":{"issuer":"https://token.actions.githubusercontent.com","claimsMatchingExpression":{"value":"claims['sub'] matches 'repo:x/*'"}}}]}""", 200, false, "trusts no one subject", "one that matches by an expression and names no subject")]
    [InlineData("""{"value":[{%M}]}""", 200, false, "does not trust repo:o@1/r@2:environment:test", "main alone")]
    [InlineData("""{"value":[{%M},{%T}],"nextLink":"https://management.azure.com/next"}""", 200, false, "trusts whoever is on a further page of the list", "a list that goes on past the page read")]
    [InlineData("""{"value":[{%M},{%T}],"nextLink":null}""", 200, true, "trusts main and test and nobody else", "a list that says it has no further page")]
    [InlineData("""{"error":{"code":"AuthorizationFailed"}}""", 403, false, "could not be read: 403", "a list that cannot be read")]
    [InlineData("not json", 200, false, "does not trust", "an answer that is no list")]
    public void TheLiveDeployIdentityTrustsMainAndTheTestEnvironmentAlone(string list, int status, bool mayGoOn, string said, string equivalenceClass)
    {
        string Filled(string text) => text.Replace("%M", MainTrust[1..^1]).Replace("%T", TestTrust[1..^1]);
        var live = CheckGitHubDeployTrusts.Judge(DeployContexts.Prod(), status, Filled(list), "repo:o@1/r@2:ref:refs/heads/main");
        Assert.True(mayGoOn == live.MayGoOn && live.Said.Contains(said), $"{equivalenceClass}: {live}");

        // A copy's try reads the live eve's list too, and is stopped by a stranger on it, never by not being let read it.
        var copy = CheckGitHubDeployTrusts.Judge(DeployContexts.TestCopy(), status, Filled(list), "repo:o@1/r@2:ref:refs/heads/main");
        Assert.Equal((mayGoOn || status == 403, live.Said), copy);
    }

    // The live deploy waits on the check, so a stranger stops it before anything is written.
    [Fact]
    public void EveryRowGitHubRunsWaitsOnWhoTheLiveIdentityTrusts()
    {
        var steps = DeployManifest.Steps();
        Assert.Contains("Azure Resource Group", steps.Single(step => step.Id == CheckGitHubDeployTrusts.StepId).RequiredBy);
        Assert.False(steps.Single(step => step.Id == CheckGitHubDeployTrusts.StepId).NeedsPerson);
        Assert.Equal([CheckGitHubDeployTrusts.StepId, "azure-permanent-resource-group"],
            steps.Where(step => step.Parent is null && !step.NeedsPerson && step.Instance is null).Select(step => step.Id).Order(StringComparer.Ordinal).Reverse());
    }

    // The live eve's group and every copy's are read whichever instance asks, and a copy's try sees them as main's deploy does.
    [Fact]
    public void EveryGroupIsReadAsTheLiveEveDeclaresIt()
    {
        var live = DeployContexts.Prod() with { TestCopies = ["test02"], GitHubDeployDeclaredResourceGroupName = "everg", GitHubDeployStorageAccountName = "evest", DeclaredStorageAccountName = "evest" };
        var instances = CheckGroupAccess.Instances(live);
        Assert.Equal(["everg", "evetestrg", "evetest02rg"], instances.Select(instance => instance.PermanentResourceGroupName));
        Assert.Equal(["eveid", "evetestid", "evetest02id"], CheckGroupAccess.DeclaredIdentities(instances[0], instances).Keys);
        Assert.Empty(CheckGroupAccess.DeclaredIdentities(instances[1], instances));

        var roles = instances.Select(CheckGroupAccess.DeclaredRoles).ToArray();
        Assert.Contains(roles[0], role => role is { Principal: "github-deploy-identity", Role: "Contributor" } && role.Scope.EndsWith("/resourceGroups/everg"));
        Assert.DoesNotContain(roles[0], role => role.Principal == RoleAssignmentGrantee.TestCopyKey);
        Assert.Contains(roles[2], role => role is { Principal: "github-deploy-identity", Role: "Contributor" } && role.Scope.EndsWith("/resourceGroups/evetest02rg"));

        // Her own factory reads each copy's bill, by a row of the copy's that no other instance has.
        Assert.All(roles[1..], copy => Assert.Contains(copy, role => role is { Principal: "data-factory-identity", Role: "Cost Management Reader", OfLiveEve: true }));
        Assert.DoesNotContain(roles[0], role => role.OfLiveEve);

        foreach (var copy in new[] { live.AsTestDeploy().ForGitHubDeploy(), live.AsTestCopy("test02")!.ForGitHubDeploy() })
            Assert.Equal(roles, CheckGroupAccess.Instances(copy).Select(CheckGroupAccess.DeclaredRoles));
    }

    // A try may make a second identity in a group and give it her roles, and it outlives the branch with nothing said.
    [Theory]
    [InlineData("eveid", MainTrust + "," + TestTrust, null, "the live eve's own")]
    [InlineData("evetestid", TestTrust, null, "a copy's own, which lives in her group")]
    [InlineData("evetestid", TestTrust + "," + MainTrust, "evetestid trusts repo:o@1/r@2:ref:refs/heads/main", "a copy's own that trusts main as well")]
    [InlineData("helper", MainTrust, "everg holds the identity helper, which is not declared and trusts repo:o@1/r@2:ref:refs/heads/main", "one nobody declared")]
    [InlineData("helper", "", "everg holds the identity helper, which is not declared and trusts nobody outside", "one nobody declared that trusts nobody yet")]
    public void AnIdentityNobodyDeclaredIsNamed(string name, string trusts, string? said, string equivalenceClass)
    {
        var instances = CheckGroupAccess.Instances(DeployContexts.Prod());
        var unknown = CheckGroupAccess.UnknownIdentities("everg", new Dictionary<string, string> { [name] = $"{{\"value\":[{trusts}]}}" },
            CheckGroupAccess.DeclaredIdentities(instances[0], instances), "repo:o@1/r@2:ref:refs/heads/main");
        Assert.True(said is null ? unknown.Count == 0 : unknown.Single().StartsWith(said), $"{equivalenceClass}: {string.Join("; ", unknown)}");
    }

    // A role given by hand is a way in nobody reviewed, so every one in the group that no row declares is said by name.
    [Theory]
    [InlineData("P1", "/SUBSCRIPTIONS/s/resourceGroups/Everg", "R1", null, "a declared role, its ids in another case")]
    [InlineData("p2", "/subscriptions/s/resourceGroups/everg", "r1", "everg: a ServicePrincipal holds the role r1 on everg, which is not declared, assignment a1", "a declared role held by somebody else")]
    [InlineData("p1", "/subscriptions/s/resourceGroups/everg", "b24988ac-6180-42a0-ab88-20f7382dd24c", "everg: a ServicePrincipal holds Contributor on everg", "a wider role than the one declared")]
    [InlineData("p1", "/subscriptions/s/resourceGroups/everg/providers/x/vaults/evekv", "r1", "everg: a ServicePrincipal holds the role r1 on evekv", "a declared role on something else in the group")]
    [InlineData("p2", "/subscriptions/s", "r1", null, "one given above the group")]
    [InlineData("p2", "/subscriptions/s/resourceGroups/evergreen", "r1", null, "another group whose name begins the same")]
    public void ARoleNobodyDeclaredIsNamed(string principal, string scope, string role, string? said, string equivalenceClass)
    {
        using var list = System.Text.Json.JsonDocument.Parse($$$"""[{"name":"a1","properties":{"principalId":"{{{principal}}}","principalType":"ServicePrincipal","scope":"{{{scope}}}","roleDefinitionId":"/subscriptions/s/providers/Microsoft.Authorization/roleDefinitions/{{{role}}}"}}]""");
        var unknown = CheckGroupAccess.UnknownAssignments("everg", "/subscriptions/s/resourceGroups/everg", list.RootElement.EnumerateArray(),
            new HashSet<string> { CheckGroupAccess.Held("p1", "r1", "/subscriptions/s/resourceGroups/everg") });
        Assert.True(said is null ? unknown.Count == 0 : unknown.Single().Said.StartsWith(said), $"{equivalenceClass}: {string.Join("; ", unknown)}");
    }

    // The owner's id comes from a tag a try could rewrite, so an identity named there is not taken for him.
    [Theory]
    [InlineData("User", 0, "the owner's own account")]
    [InlineData("ServicePrincipal", 1, "an identity whose id was written in the tag")]
    [InlineData("Group", 1, "a group whose id was written in the tag")]
    public void OnlyAPersonIsTakenForTheOwner(string principalType, int named, string equivalenceClass)
    {
        const string Group = "/subscriptions/s/resourceGroups/everg";
        using var list = System.Text.Json.JsonDocument.Parse($$$"""[{"name":"a1","properties":{"principalId":"p1","principalType":"{{{principalType}}}","scope":"{{{Group}}}","roleDefinitionId":"/x/r1"}}]""");
        var unknown = CheckGroupAccess.UnknownAssignments("everg", Group, list.RootElement.EnumerateArray(), new HashSet<string> { CheckGroupAccess.HeldByAPerson("p1", "r1", Group) });
        Assert.True(unknown.Count == named, $"{equivalenceClass}: {string.Join("; ", unknown)}");
    }

    // Azure keeps a role after what it was given on is deleted, and nobody can use one.
    [Theory]
    [InlineData("/g/providers/x/accounts/old", true, "a resource no longer there")]
    [InlineData("/g/providers/x/accounts/oldest", false, "one still there whose name begins the same as one gone")]
    [InlineData("/g/providers/X/accounts/Oldest/projects/p", false, "a part of one still there, in another case")]
    [InlineData("/g", false, "the group itself")]
    public void ARoleOnSomethingDeletedReachesNothing(string scope, bool gone, string equivalenceClass)
    {
        Assert.True(gone == CheckGroupAccess.IsGone("/g", scope, ["/g/providers/x/accounts/oldest"]), equivalenceClass);
        Assert.False(CheckGroupAccess.IsGone("/g", scope, null), $"{equivalenceClass}, when what is there could not be read");
    }

    // Main's deploy fails on what it finds or could not read; a try only says it, since the next branch did not leave it there.
    [Fact]
    public void OnlyMainsDeployFailsOnWhoNobodyDeclared()
    {
        Assert.True(CheckGroupAccess.Judge(DeployContexts.Prod(), [], [], ["left on something gone"], 3).MayGoOn);
        Assert.Equal((false, "stranger"), CheckGroupAccess.Judge(DeployContexts.Prod(), [], ["stranger"], [], 3));
        Assert.Equal((false, "unread"), CheckGroupAccess.Judge(DeployContexts.Prod(), ["unread"], [], [], 3));
        Assert.Equal((true, "stranger; unread"), CheckGroupAccess.Judge(DeployContexts.TestCopy(), ["unread"], ["stranger"], [], 3));
    }

    // GitHub's run is told the ids it would otherwise ask for unsigned; a run that is not this repository's, or is told no id, asks as before.
    [Theory]
    [InlineData("o/r", "1", "2", "repo:o@1/r@2:ref:refs/heads/main")] // on GitHub
    [InlineData("x/y", "1", "2", null)]                               // another repository's run
    [InlineData(null, null, null, null)]                              // the owner's device
    public void GitHubsOwnRunSaysTheRepositorysIds(string? repository, string? ownerId, string? repositoryId, string? expected)
        => Assert.Equal(expected, DeployGitHubDeployIdentity.SubjectOnGitHub("o/r", name => name switch
        {
            "GITHUB_REPOSITORY" => repository,
            "GITHUB_REPOSITORY_OWNER_ID" => ownerId,
            _ => repositoryId
        }));

    // A copy's identity trusts the test environment and nobody else, or main's rights and a branch's would meet in one identity again.
    [Theory]
    [InlineData(TestTrust, true, "the test environment alone")]
    [InlineData(TestTrust + "," + MainTrust, false, "main as well")]
    [InlineData(MainTrust, false, "main in its place")]
    [InlineData(TestTrust + ",{\"properties\":{\"issuer\":\"https://elsewhere.example\",\"subject\":\"repo:o@1/r@2:environment:test\"}}", false, "the same subject as another issuer names it")]
    [InlineData(TestTrust + ",{\"properties\":{\"issuer\":\"https://token.actions.githubusercontent.com\",\"claimsMatchingExpression\":{\"value\":\"claims['sub'] matches 'repo:x/*'\"}}}", false, "one that matches by an expression and names no subject")]
    [InlineData("", false, "nobody, as when the list could not be read")]
    public void ATestCopysIdentityTrustsTheTestEnvironmentAlone(string credentials, bool asDeclared, string equivalenceClass)
        => Assert.True(asDeclared == DeployGitHubDeployIdentity.TrustsAsDeclared(DeployContexts.TestCopy(), $"{{\"value\":[{credentials}]}}", "repo:o@1/r@2:ref:refs/heads/main"), equivalenceClass);

    private const string TestTrust = "{\"properties\":{\"issuer\":\"https://token.actions.githubusercontent.com\",\"subject\":\"repo:o@1/r@2:environment:test\"}}";
    private const string MainTrust = "{\"properties\":{\"issuer\":\"https://token.actions.githubusercontent.com\",\"subject\":\"repo:o@1/r@2:ref:refs/heads/main\"}}";

    // GitHub's run reads the directory ids off its group's tags, so a tag missing, stale, or for an id the directory lacks keeps the row from confirming.
    [Theory]
    [InlineData("app", "group", "app", "group", "")] // both carried
    [InlineData("app", null, "app", "group", "maas-eve-users-group-id")] // the group tag missing
    [InlineData("old", "group", "app", "group", "maas-application-registration-client-id")] // a stale client id
    [InlineData("app", "group", null, "group", "maas-application-registration-client-id")] // the directory holds no registration yet
    public void TheGitHubDeployGroupCarriesTheDirectoryIds(string? appTag, string? groupTag, string? app, string? group, string differing)
    {
        var tags = new Dictionary<string, string>();
        if (appTag is not null) tags[DeployGitHubDeployResourceGroup.ApplicationClientIdTag] = appTag;
        if (groupTag is not null) tags[DeployGitHubDeployResourceGroup.EveUsersGroupIdTag] = groupTag;
        var wanted = new Dictionary<string, string?> { [DeployGitHubDeployResourceGroup.ApplicationClientIdTag] = app, [DeployGitHubDeployResourceGroup.EveUsersGroupIdTag] = group };

        Assert.Equal(differing, string.Join(",", DeployGitHubDeployResourceGroup.Differing(tags, wanted)));
    }

    // A role a grant names but the roles list does not declare fails its row at deploy time, as the GitHub deploy identity's first grant did.
    [Fact]
    public void EveryRoleAGrantNamesIsDeclared()
    {
        var context = DeployContexts.Create();
        var roles = DeployManifest.Roles().Select(role => role.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = DeployManifest.Resources(context).SelectMany(resource => DeployManifest.GrantsFor(resource.Id, context))
            .Where(grant => grant.Mechanism == GrantMechanisms.Arm)
            .Select(grant => grant.Role).Distinct();

        Assert.All(named, role => Assert.Contains(role, roles));
    }

    // No resource step grants a role itself, so every grant shows, and is retried, as its own row.
    [Fact]
    public void EveryManifestGrantIsMadeByARoleAssignmentRow()
    {
        var owners = DeployManifest.Resources(DeployContexts.Create())
            .SelectMany(resource => resource.Grants)
            .Select(grant => grant.GrantedBy)
            .Where(owner => !owner.StartsWith("role-assignment-", StringComparison.Ordinal))
            .Distinct()
            .ToArray();

        Assert.Empty(owners);
    }

    // The function app is reached only by those holding its invoke role: you, the Data Factory, the API Management gateway, and on a test copy alone the GitHub deploy identity and the copy's own.
    [Fact]
    public void TheInvokeRoleIsAssignedToYouTheDataFactoryTheGatewayAndOnTestTheDeployIdentity()
    {
        var holders = DeployManifest.GrantsFor("azure-application-registration", DeployContexts.Create())
            .Where(grant => grant.Mechanism == GrantMechanisms.AppRole && grant.Role == maas.Providers.FunctionAppRoutes.InvokeRole)
            .Select(grant => grant.Principal)
            .OrderBy(principal => principal, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["api-management-identity", "data-factory-identity", "github-deploy-identity", "signed-in-user", "test-copy-identity"], holders);
    }

    // A branch's test deploy calls test as GitHub's identity, which main's deploy also signs in as, so only a test row may grant it the invoke role:
    // a row for prod or for the GitHub deploy's instance would let a branch's code call prod.
    [Fact]
    public void OnlyATestRowGrantsTheDeployIdentityTheInvokeRole()
    {
        var steps = DeployManifest.Steps();
        var granting = steps.Where(step => step.RoleAssignment is { Grantee: "github-deploy-identity", Resource: "Call Handler" }).ToArray();

        var row = Assert.Single(granting);
        Assert.Equal("test-deploy-role-assignment-github-deploy-call-handler", row.Id);
        Assert.True(DeployStepCatalog.IsTestOnly(row, steps));
    }

    // The live eve and the first test copy alone may add people to the directory, each by a person's row that works on its own function app, and no further
    // copy has one. decision-eve-adds-people-as-her-own-identity
    [Fact]
    public void OnlyTheLiveEveAndTheFirstCopyAreGivenThePermissionToAddPeople()
    {
        var context = DeployContexts.Prod() with { TestCopies = ["test02"] };
        var rows = DeployStepCatalog.Build(new DeployStepServices(_ => null!, () => null, () => context, () => []))
            .Where(entry => entry.Declared.Id.EndsWith("add-user-permission", StringComparison.Ordinal)).ToList();

        Assert.All(rows, row => Assert.True(row.Declared.NeedsPerson));
        Assert.Equal(
            [("github-deploy-add-user-permission", context.ForGitHubDeploy().CallHandlerName), ("test-deploy-add-user-permission", context.AsTestDeploy().ForGitHubDeploy().CallHandlerName)],
            rows.Select(row => (row.Declared.Id, Assert.Single(row.Steps).ExpectedName(context)!)));
    }

    // What the identity holds in the directory is read whole, so anything past the one permission and the one group is named, not passed over.
    [Theory]
    [InlineData("""{"value":[]}""", """{"value":[]}""", false, false, 0, "nothing yet")]
    [InlineData("""{"value":[{"resourceId":"graph","appRoleId":"create","id":"given"},{"resourceId":"other","appRoleId":"x"}]}""", """{"value":[{"id":"group"}]}""", true, true, 0, "the two it was given, and a role that is not the directory's")]
    [InlineData("""{"value":[{"resourceId":"graph","appRoleId":"wider"}]}""", """{"value":[{"id":"eves-group"}]}""", false, false, 2, "a wider permission and another group")]
    public void AnythingPastTheOnePermissionAndTheOneGroupIsNamed(string assignments, string owned, bool mayCreate, bool ownsGroup, int beyond, string equivalenceClass)
    {
        using var held = System.Text.Json.JsonDocument.Parse(assignments);
        using var groups = System.Text.Json.JsonDocument.Parse(owned);
        var holding = DeployAddUserPermission.Read(held.RootElement, groups.RootElement, "graph", "create", "group");

        Assert.True(holding.MayCreate == mayCreate && holding.OwnsGroup == ownsGroup && holding.Beyond.Count == beyond && holding.AssignmentId == (mayCreate ? "given" : null), equivalenceClass);
    }

    // On the copy the permission lasts for one try: once the pretend person is there, or the tag says the try is over, it is taken back and never given again, since
    // the copy runs any pushed branch's code before anyone reads it. The live eve keeps hers, whatever is there.
    [Theory]
    [InlineData(false, false, false, false, false, "Grant,Own", "the first run gives both")]
    [InlineData(false, false, false, true, true, "", "both held and the person still to come")]
    [InlineData(false, false, true, true, true, "Tag,TakeBack,Disown,Delete", "the person is there, so the try is over")]
    [InlineData(false, true, false, false, false, "", "over, and nothing is given again")]
    [InlineData(false, true, true, true, false, "TakeBack,Delete", "a run that failed partway is finished by the next")]
    [InlineData(true, false, false, false, false, "Grant,Own", "the live eve's first run gives both")]
    [InlineData(true, true, true, true, true, "", "the live eve keeps both and deletes nobody, even a person of the pretend one's name")]
    public void ThePermissionToAddPeopleIsTakenBackOnceTried(bool lasts, bool tried, bool personThere, bool mayCreate, bool ownsGroup, string expected, string equivalenceClass)
        => Assert.True(string.Join(",", DeployAddUserPermission.Next(lasts, tried, personThere, new DeployAddUserPermission.Holding(mayCreate, ownsGroup, []))) == expected, equivalenceClass);

    // The line a public log carries says what became of the pretend person and never the password in the answer.
    [Theory]
    [InlineData(200, """{"output":{"inGroup":true,"oneTimePassword":"Secret-1"}}""", "added, and in the copy's own group", "added")]
    [InlineData(200, """{"output":{"inGroup":false,"oneTimePassword":"Secret-1"}}""", "may not put it in its group", "the group refused")]
    [InlineData(500, """{"output":null,"errors":[{"message":"Another object with the same value for property userPrincipalName already exists."}]}""", "already added", "added by an earlier try")]
    [InlineData(500, """{"output":null,"errors":[{"message":"eve may not add people yet"}]}""", "not added, 500: eve may not add people yet", "not granted yet")]
    [InlineData(0, "Secret-1 cut short", "not added, 0: no reason given", "an answer that cannot be read")]
    public void ThePretendPersonsLineNeverCarriesTheirPassword(int status, string body, string says, string equivalenceClass)
    {
        string line = TestInstanceUse.PretendPersonLine(status, body);

        Assert.True(line.Contains(says, StringComparison.Ordinal) && !line.Contains("Secret-1", StringComparison.Ordinal), equivalenceClass);
    }

    // A test deploy fails when test does not answer, and waits rather than fails while the person row granting the deploy identity has not run.
    [Theory]
    [InlineData(200, """{"status":"Succeeded","output":{},"errors":[]}""", TestInstanceUse.Outcome.Answered)] // answered
    [InlineData(200, """{"status":"Failed","output":null,"errors":[]}""", TestInstanceUse.Outcome.Failed)]     // ran and failed inside
    [InlineData(401, "", TestInstanceUse.Outcome.NotGranted)]                                                     // Easy Auth or CheckCaller refused: not granted yet
    [InlineData(500, "boom", TestInstanceUse.Outcome.Failed)]                                                     // the function threw
    [InlineData(0, "timed out", TestInstanceUse.Outcome.Failed)]                                                  // no answer at all
    [InlineData(200, "not json", TestInstanceUse.Outcome.Failed)]                                                 // an answer no envelope can be read from
    public void UsingTestJudgesEachAnswer(int status, string body, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.Judge(status, body).Outcome);

    // enrich_prompt says Succeeded even when it could not remember, so a chat still gets its instructions; a deploy that broke memory must fail all the same.
    [Theory]
    [InlineData("recallError", TestInstanceUse.Outcome.Failed)]      // nothing recalled
    [InlineData("chunksError", TestInstanceUse.Outcome.Failed)]      // the memories could not be read
    [InlineData("instructionError", TestInstanceUse.Outcome.Failed)] // the instructions could not be read
    [InlineData("embeddingError", TestInstanceUse.Outcome.Failed)]   // the prompt was given no vector to search by
    [InlineData("cacheError", TestInstanceUse.Outcome.Answered)]     // slower, and still remembered
    [InlineData("", TestInstanceUse.Outcome.Answered)]               // a clean answer
    public void AnAnswerWithoutMemoryIsNoAnswer(string failedPart, TestInstanceUse.Outcome expected)
    {
        var shown = new System.Text.Json.Nodes.JsonObject { ["enrichedPrompt"] = "Ask" };
        if (failedPart.Length > 0)
            shown[failedPart] = "refused";
        string envelope = maas.Functions.InvokeEnvelope.Succeeded(maas.Functions.EnrichEntryPoints.ChatText(shown)).ToJsonString();

        Assert.Equal(expected, TestInstanceUse.Judge(200, envelope).Outcome);

        // The factory hands back the same envelope as its call's output, read out of its own list of what the run did.
        var activities = DeployDataFactoryPipelines.ActivityRunsIn(
            $$"""{"value":[{"activityName":"{{maas.Data.DataFactoryPipelinePublication.AskActivity}}","status":"Succeeded","output":{{envelope}}}]}""");
        Assert.Equal(expected, TestInstanceUse.JudgeRun("Succeeded", string.Empty, activities).Outcome);
    }

    // Asked for the one fact it was told, the copy must bring it back: every other check passed with recall broken.
    [Theory]
    [InlineData("The lamp aboard the ship Brave Lisbon Otter is amber.", TestInstanceUse.Outcome.Answered)] // remembered
    [InlineData("", TestInstanceUse.Outcome.Failed)]                                                           // nothing remembered, though the question and an instruction hold the words
    [InlineData("The lamp aboard the ship Merry Lynx of Dover is amber.", TestInstanceUse.Outcome.Failed)]     // an earlier try's memory only
    public void ATryFailsWhenTheFactItToldIsNotRemembered(string remembered, TestInstanceUse.Outcome expected)
    {
        string memory = remembered.Length == 0 ? string.Empty
            : $"\n\n{maas.Data.PackedMemories.Header}\n{maas.Data.PackedMemories.HeadingOf(1, maas.Data.ChunkKinds.Fact)} {maas.Data.PackedMemories.Chunk("2026-12-24 18:24", remembered)}";
        var shown = new System.Text.Json.Nodes.JsonObject { ["enrichedPrompt"] = $"Write links in amber.{memory}\n\n{TestInstanceUse.Question("Brave Lisbon Otter")}" };
        string envelope = maas.Functions.InvokeEnvelope.Succeeded(maas.Functions.EnrichEntryPoints.ChatText(shown)).ToJsonString();

        Assert.Equal(expected, TestInstanceUse.JudgeRemembered(200, envelope, "Brave Lisbon Otter", []).Outcome);
    }

    // The road through nodes answers 200 with nothing found too, so only the fact reached by a node of its own passes; packed or just missed is the same to it.
    [Theory]
    [InlineData("lisbon", "The lamp aboard the ship Brave Lisbon Otter is amber.", "", TestInstanceUse.Outcome.Answered)] // reached and packed
    [InlineData("lisbon", "", "The lamp aboard the ship Brave Lisbon Otter is amber.", TestInstanceUse.Outcome.Answered)] // reached, and too few to stand out
    [InlineData("harbor", "The lamp aboard the ship Brave Lisbon Otter is amber.", "", TestInstanceUse.Outcome.Failed)]   // the word's own node not found
    [InlineData("lisbon", "The harbor lamp is green.", "", TestInstanceUse.Outcome.Failed)]                               // led somewhere else
    [InlineData("", "", "", TestInstanceUse.Outcome.Failed)]                                                              // no node at all
    public void ATryFailsWhenTheFactIsNotReachedThroughItsNodes(string node, string packed, string missed, TestInstanceUse.Outcome expected)
    {
        static System.Text.Json.Nodes.JsonArray Of(string name, string text) => text.Length == 0 ? [] : [new System.Text.Json.Nodes.JsonObject { [name] = text }];
        var output = new System.Text.Json.Nodes.JsonObject
        {
            ["words"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["word"] = "lisbon", ["nearest"] = Of("node", node) }),
            ["throughNodes"] = new System.Text.Json.Nodes.JsonObject { ["packed"] = Of("chunk", packed), ["notPacked"] = Of("text", missed), ["memories"] = 1, ["why"] = "" },
            ["today"] = new System.Text.Json.Nodes.JsonObject { ["memories"] = 2 },
        };

        Assert.Equal(expected, TestInstanceUse.JudgeTryRecall(200, maas.Functions.InvokeEnvelope.Succeeded(output).ToJsonString(), "Brave Lisbon Otter").Outcome);
    }

    // A try of Gold passes on what a model says either way, and fails where none could be asked or read.
    [Theory]
    [InlineData("""{"near":[{}],"steps":[{}],"message":"Nothing close to it is the same matter."}""", TestInstanceUse.Outcome.Answered)] // asked, and nothing married
    [InlineData("""{"near":[{}],"steps":[{}],"message":"Married with 1","gold":{"memory":"Biscuit is a parrot."}}""", TestInstanceUse.Outcome.Answered)] // married
    [InlineData("""{"near":[{}],"steps":[{"reply":"{\"memories\":[]}"}],"message":"Married with 1","gold":{"memory":"Biscuit is a parrot.","subject":"Biscuit","topic":""}}""", TestInstanceUse.Outcome.Failed)] // judged, and joined with no topic
    [InlineData("""{"near":[],"steps":[],"message":"Nothing is left beside it, and no prompt in use names what it is of."}""", TestInstanceUse.Outcome.Failed)] // nothing close, though every try says the same
    [InlineData("""{"message":"Gold failed: Marry Duplicates did not answer: busy"}""", TestInstanceUse.Outcome.Failed)] // a model that did not answer
    public void ATryOfGoldFailsWhereNoModelCouldBeAsked(string memory, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.JudgeGold(200, maas.Functions.InvokeEnvelope.Succeeded(System.Text.Json.Nodes.JsonNode.Parse($"{{\"message\":\"1\",\"memories\":[{memory}]}}")!).ToJsonString()).Outcome);

    // What was kept is waited for until it has all landed, and fails where a Gold taken into another still stands, or Silver is still offered beside the Gold it is in.
    [Theory]
    [InlineData("2|new", 0, TestInstanceUse.Outcome.Answered)]
    [InlineData("1|new", 0, null)]                                    // a look back still to land
    [InlineData("2", 0, null)]                                        // the Gold still to land
    [InlineData("2|new,old", 0, TestInstanceUse.Outcome.Failed)]      // the Gold it took in was not ended
    [InlineData("2|new", 1, TestInstanceUse.Outcome.Failed)]          // its Silver would be married again
    public void KeptGoldIsReadBackWhole(string landed, int offered, TestInstanceUse.Outcome? expected)
    {
        var output = System.Text.Json.Nodes.JsonNode.Parse("""{"memories":[{"near":[{}],"gold":{"id":"old","goldIds":[]}},{"near":[{}],"gold":{"id":"new","goldIds":["old"]}},{"message":"Married just above."}]}""")!;
        var parts = landed.Split('|');
        var ids = parts.Length > 1 ? parts[1].Split(',') : [];
        string Cell(string? id) => id is null ? $"[{parts[0]},null,null,null,null,null,null]" : $"[null,\"{id}\",\"Biscuit is a parrot.\",[\"s1\"],[\"b1\"],[\"t1\"],{offered}]";
        string rows = $$"""{"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"Looks"},{"ColumnName":"GoldId"},{"ColumnName":"Chunk"},{"ColumnName":"SilverIds"},{"ColumnName":"ChunkKeys"},{"ColumnName":"TranscriptIds"},{"ColumnName":"StillOffered"}],"Rows":[{{string.Join(",", ids.Prepend(null).Select(Cell))}}]}]}""";

        Assert.Equal(expected, TestInstanceUse.JudgeGoldKept(maas.Functions.InvokeEnvelope.Succeeded(output).ToJsonString(), maas.Data.KustoTable.Read(rows))?.Outcome);
    }

    // A word both ships held would lead each question to both memories, and the try would pass with the parts not kept apart; every minute that can name a ship.
    [Fact]
    public void TheTwoShipsOfATryShareNoWord()
    {
        var start = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        Assert.All(Enumerable.Range(0, 8000).Select(minute => start.AddMinutes(minute)), said => Assert.Empty(TestInstanceUse.Ship(said).Split(' ').Intersect(TestInstanceUse.OtherShip(said).Split(' '))));
    }

    // Two questions in one message pass only when each ship is reached and each part was measured alone; the message itself has to be one that recall splits.
    [Theory]
    [InlineData(2, "Proud Riga Lynx", TestInstanceUse.Outcome.Answered)]
    [InlineData(1, "Proud Riga Lynx", TestInstanceUse.Outcome.Failed)] // both reached by a message taken whole
    [InlineData(2, "", TestInstanceUse.Outcome.Failed)]                // the second part led nowhere
    public void ATryFailsWhenAMessageInTwoPartsIsNotRecalledForByEach(int lines, string second, TestInstanceUse.Outcome expected)
    {
        var call = TestInstanceUse.TryRecallInParts("Brave Lisbon Otter", "Proud Riga Lynx");
        Assert.Equal(2, maas.Data.RecallRules.Parts(call.Body[maas.Data.NodeRecall.PromptField]!.GetValue<string>(), maas.Data.NodeRecall.PageRules).Count);

        var reached = new[] { "Brave Lisbon Otter", second }.Where(ship => ship.Length > 0).Select(ship => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["chunk"] = $"The lamp aboard the ship {ship} is amber." });
        var output = new System.Text.Json.Nodes.JsonObject
        {
            ["words"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["word"] = "lisbon", ["nearest"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["node"] = "lisbon" }) }),
            ["throughNodes"] = new System.Text.Json.Nodes.JsonObject
            {
                ["packed"] = new System.Text.Json.Nodes.JsonArray(reached.ToArray()),
                ["notPacked"] = new System.Text.Json.Nodes.JsonArray(),
                ["lines"] = new System.Text.Json.Nodes.JsonArray(Enumerable.Repeat(0.5, lines).Select(line => (System.Text.Json.Nodes.JsonNode?)line).ToArray()),
            },
            ["today"] = new System.Text.Json.Nodes.JsonObject { ["memories"] = 2 },
        };

        Assert.Equal(expected, TestInstanceUse.JudgeTryRecallInParts(200, maas.Functions.InvokeEnvelope.Succeeded(output).ToJsonString(), "Brave Lisbon Otter", "Proud Riga Lynx").Outcome);
    }

    // A look up that could not read one place must fail the try, though it answered 200.
    [Theory]
    [InlineData(null, TestInstanceUse.Outcome.Answered)]           // everywhere searched
    [InlineData("the queue, refused", TestInstanceUse.Outcome.Failed)] // one place refused
    public void ATryFailsWhenALookUpCouldNotSearchEverywhere(string? failure, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.JudgeLookUp(200, maas.Functions.InvokeEnvelope.Succeeded(
            maas.Data.EarlierAnswers.Text([], failure is null ? [] : [failure], _ => "")).ToJsonString()).Outcome);

    // The call's own questions are the proof the list reads what was asked; one left out, or one searched only in part, must fail the try.
    [Theory]
    [InlineData(2, null, TestInstanceUse.Outcome.Answered)]              // both questions, everywhere searched
    [InlineData(1, null, TestInstanceUse.Outcome.Failed)]                // one left out
    [InlineData(2, "Decisions, refused", TestInstanceUse.Outcome.Failed)] // one place refused
    public void ATryFailsWhenTheQuestionsAskedAreNotAllListed(int listed, string? failure, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.JudgeQuestionsAsked(200, maas.Functions.InvokeEnvelope.Succeeded(
            maas.Data.EarlierAnswers.AskedText(TestInstanceUse.CallSayings.Take(listed).Select(saying => new maas.Data.AskedQuestion(DateTimeOffset.UnixEpoch,
                maas.Data.WhereWeAre.QuestionIn(saying.Response)!, [], failure is null ? [] : [failure])).ToArray(), 0, 1, _ => "")).ToJsonString()).Outcome);

    // A fact cut in two or never written down is no fault of recall, and the reader is sent to the right place with what was written and what came back.
    [Theory]
    [InlineData("Eve says the lamp aboard the ship Brave Lisbon Otter is amber.", "written down whole, so look at recall")]                  // whole, and not brought back
    [InlineData("Eve says the lamp is aboard the ship Brave Lisbon Otter.|Eve says the lamp is amber.", "cut in two")]                      // cut in two
    [InlineData("Eve says the lamp is amber.", "never written down")]                                                                       // the ship left out
    [InlineData(null, "could not be read")]                                                                                                 // the read failed
    public void ATrySaysWhyTheFactDidNotComeBack(string? written, string expected)
    {
        const string cameBack = "Eve says the lamp is aboard the ship Brave Lisbon Otter.";
        string memory = $"{maas.Data.PackedMemories.Header}\n{maas.Data.PackedMemories.HeadingOf(1, maas.Data.ChunkKinds.Fact)} {maas.Data.PackedMemories.Chunk("2026-12-24 18:24", cameBack)}";
        string envelope = maas.Functions.InvokeEnvelope.Succeeded(maas.Functions.EnrichEntryPoints.ChatText(new System.Text.Json.Nodes.JsonObject { ["enrichedPrompt"] = $"{memory}\n\n{TestInstanceUse.Question("Brave Lisbon Otter")}" })).ToJsonString();
        var (outcome, detail) = TestInstanceUse.JudgeRemembered(200, envelope, "Brave Lisbon Otter", written?.Split('|'));

        Assert.Equal(TestInstanceUse.Outcome.Failed, outcome);
        Assert.Contains(expected, detail, StringComparison.Ordinal);
        Assert.Contains(cameBack, detail.Split("; written down: ")[0], StringComparison.Ordinal);
        Assert.Contains($"written down: {written?.Replace("|", " | ", StringComparison.Ordinal) ?? "nothing"}", detail, StringComparison.Ordinal);
    }

    // A fact cut in two counted as landed, so it was never told again and turned seven finished changes back: a chunk counts only when it alone can answer.
    [Theory]
    [InlineData("Eve says the lamp aboard the ship brave lisbon otter is Amber.", true)] // whole, in whatever case
    [InlineData("Eve says the lamp is aboard the ship Brave Lisbon Otter.", false)]      // the ship without its lamp
    [InlineData("Eve says the lamp is amber.", false)]                                   // the lamp without its ship
    public void AChunkHoldsTheFactOnlyWithShipAndLampTogether(string chunk, bool expected)
        => Assert.Equal(expected, TestInstanceUse.HoldsFact(chunk, "Brave Lisbon Otter"));

    // Two tries that named one ship could answer for each other, which is how the harbor lamp passed with recall broken.
    [Fact]
    public void TriesOfFiveDaysNeverNameOneShip()
    {
        var first = new DateTimeOffset(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);
        const int minutes = 5 * 24 * 60;

        Assert.Equal(minutes, Enumerable.Range(0, minutes).Select(minute => TestInstanceUse.Ship(first.AddMinutes(minute))).Distinct().Count());
    }

    // On December 24, 2026 a sound change failed its try because the copy's chunks never held the ship's name, so the fact is told once more, never oftener.
    [Theory]
    [InlineData(30, 0, true)]    // landed as it does on most tries
    [InlineData(100, 1, true)]   // landed once told again
    [InlineData(null, 1, false)] // never landed, so the try goes on to fail
    public async Task AFactThatDoesNotLandIsToldOnceMore(int? landsAt, int toldAgain, bool expected)
    {
        int seconds = 0, told = 0;
        bool landed = await TestInstanceUse.WaitForFactAsync(
            () => Task.FromResult(seconds >= landsAt),
            () => { told++; return Task.CompletedTask; },
            () => TimeSpan.FromSeconds(seconds),
            () => { seconds += 5; return Task.CompletedTask; });

        Assert.Equal((expected, toldAgain), (landed, told));
    }

    // An answer that said Succeeded and held no turn, or an earlier try's, passed as a turn read back.
    [Theory]
    [InlineData(0, TestInstanceUse.Outcome.Answered)]   // the turn just sent
    [InlineData(-10, TestInstanceUse.Outcome.Failed)]   // an earlier try's, the same words
    [InlineData(null, TestInstanceUse.Outcome.Failed)]  // no turn at all
    public void ATryFailsWhenTheTurnItSentDoesNotReadBack(int? minutes, TestInstanceUse.Outcome expected)
    {
        var said = new DateTimeOffset(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);
        var turn = minutes is { } after
            ? new System.Text.Json.Nodes.JsonObject
            {
                ["timestamp"] = said.AddMinutes(after).UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["prompt"] = new System.Text.Json.Nodes.JsonObject { ["text"] = TestInstanceUse.Prompt },
            }
            : null;
        string envelope = maas.Functions.InvokeEnvelope.Succeeded(new System.Text.Json.Nodes.JsonObject { ["turn"] = turn }).ToJsonString();

        Assert.Equal(expected, TestInstanceUse.JudgeReadBack(200, envelope, said).Outcome);
    }

    // The averages are left out of a drawn turn when their read fails.
    [Theory]
    [InlineData("""{"embed":1,"words":2,"query":3,"pack":0,"response":5}""", TestInstanceUse.Outcome.Answered)] // every time told
    [InlineData("""{"embed":1,"words":2,"query":3,"pack":0}""", TestInstanceUse.Outcome.Failed)]                // one source gave no row
    [InlineData("null", TestInstanceUse.Outcome.Failed)]                                                                // the read failed
    public void ATryFailsWhenTheAverageTimesAreNotRead(string averages, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.JudgeTimes(200, maas.Functions.InvokeEnvelope.Succeeded(new System.Text.Json.Nodes.JsonObject
            { [maas.Data.BoxTimes.AverageField] = System.Text.Json.Nodes.JsonNode.Parse(averages) }).ToJsonString()).Outcome);

    // The averages stand on words a kept Packed Prompt is written in, so a try fails where one of them no longer reads, and a copy with no day behind it is no failure.
    [Theory]
    [InlineData("""["2026-12-29"]""", """{"prompts":{},"parse":{},"closest":{},"kept":{},"instructions":{},"queryMs":{},"bronzeChunks":{},"bronzeNodes":{}}""", TestInstanceUse.Outcome.Answered)] // each source read
    [InlineData("""["2026-12-29"]""", """{"prompts":{},"parse":{},"kept":{},"instructions":{},"queryMs":{},"bronzeChunks":{},"bronzeNodes":{}}""", TestInstanceUse.Outcome.Failed)]                // the scores not read
    [InlineData("[]", "{}", TestInstanceUse.Outcome.Answered)]                                                                                                                                      // a copy just made
    [InlineData("null", "{}", TestInstanceUse.Outcome.Failed)]                                                                                                                                      // no answer of ours
    public void ATryFailsWhenTheAveragesAreNotRead(string days, string averages, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.JudgeAverages(200, maas.Functions.InvokeEnvelope.Succeeded(new System.Text.Json.Nodes.JsonObject
            { ["days"] = System.Text.Json.Nodes.JsonNode.Parse(days), ["averages"] = System.Text.Json.Nodes.JsonNode.Parse(averages) }).ToJsonString()).Outcome);

    // Two made-up turns are held to what they come to by hand.
    [Theory]
    [InlineData("pull 10", TestInstanceUse.Outcome.Answered)] // what they come to
    [InlineData("pull 30", TestInstanceUse.Outcome.Failed)]   // a number counted twice
    public void ATryHoldsTheAveragesToTwoMadeUpTurns(string beside, TestInstanceUse.Outcome expected)
        => Assert.Equal(expected, TestInstanceUse.JudgePretendAverages(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Name", "Day", "Total", "Count"],
            $"{TestInstanceUse.PretendAverages.Replace(", ", ",", StringComparison.Ordinal)},{beside}".Split(',').Select(each => (Name: each[..each.LastIndexOf(' ')], Value: each[(each.LastIndexOf(' ') + 1)..]))
                .Select(each => new System.Text.Json.Nodes.JsonNode?[] { each.Name, "2026-12-30T00:00:00Z", double.Parse(each.Value, System.Globalization.CultureInfo.InvariantCulture), 1 }).ToArray()))).Outcome);

    // In Flight says whether the test copy is up and what it last tried from this line alone, so a try that failed anywhere never reads as passed.
    [Theory]
    [InlineData("success", true, 0, "#684 My web page | five boxes", "Try of evetest: up, passed, #684 My web page | five boxes")] // every row and every question
    [InlineData("failure", true, 0, "#684 Page", "Try of evetest: up, failed, #684 Page")]                                         // a row failed, the old copy answers
    [InlineData("success", true, 1, "#684 Page", "Try of evetest: up, failed, #684 Page")]                                         // deployed and gave a wrong answer
    [InlineData("failure", false, 3, "", "Try of evetest: not answering, failed, a change with no name yet")]                      // down, pushed before its pull request
    [InlineData("cancelled", true, 0, "#684 Page", null)]                                                                          // stopped, so nothing was tried
    public void WhatTheTestCopyLastTriedIsOneLine(string rows, bool up, int notAnswering, string change, string? expected)
        => Assert.Equal(expected, TestInstanceUse.TryLine("evetest", rows, up, notAnswering, change));

    // Main's deploy passed twice while real prompts were answered without memory, so what they came to is read: two fail it, one is said, none passes.
    [Theory]
    [InlineData(new[] { "INFO", "INFO" }, true, false, "all 2 prompts")]    // all kept it
    [InlineData(new string[0], true, false, "no prompt was packed")]        // nobody asked, said so and not called healthy memory
    [InlineData(new[] { "INFO", "WARN" }, true, true, "1 of 2 prompts")]    // one, a warning
    [InlineData(new[] { "WARN", "INFO", "warn" }, false, true, "2 of 3")]   // two, whatever the case of the level
    public void ADeployFailsWhenRealPromptsLostTheirMemory(string[] levels, bool passed, bool warned, string said)
    {
        string rows = string.Join(",", levels.Select((level, at) => $$"""["2026-12-24T21:0{{9 - at}}:00Z","{{level}}","Packed a prompt in 2661 ms: Runaway query"]"""));
        var packed = maas.Data.KustoTable.Read($$"""{"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"Timestamp"},{"ColumnName":"Level"},{"ColumnName":"Message"}],"Rows":[{{rows}}]}]}""");
        Assert.Equal(levels.Length, packed.Count);

        var judged = LivePrompts.Judge(packed, DateTimeOffset.Parse("2026-12-24T20:57:00Z", System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal((passed, warned), (judged.Passed, judged.Warned));
        Assert.Contains(said, judged.Detail, StringComparison.Ordinal);
        if (warned)
            Assert.Contains("the last at 21:0", judged.Detail, StringComparison.Ordinal);
    }

    // Each deploy, newest first and this one at the top, is its commit, how it ended and the minutes ago it began and ended.
    [Theory]
    [InlineData("b - 4 0|a success 20 16", 30)]                          // an ordinary one: the whole half hour
    [InlineData("b - 4 0|a failure 20 16", 4)]                           // the cure: from when it began
    [InlineData("a - 4 0|a failure 10 6|z success 40 36", 30)]           // the same commit run again mends nothing
    [InlineData("c - 4 0|b success 14 10|a failure 25 21", 10)]          // the one after the cure: from when the cure was live
    [InlineData("c - 4 0|b failure 14 10|a success 60 56", 4)]           // the cure of a second failure
    [InlineData("c - 4 0|b cancelled 14 10|a failure 25 21", 4)]         // one stopped on the way is passed over
    [InlineData("c - 4 0|b success 60 56|a failure 90 86", 30)]          // a cure long ago
    [InlineData("", 30)]                                                 // the list could not be read
    public void ACureIsNotFailedForTheFaultItMends(string deploys, int minutes)
    {
        var now = DateTimeOffset.Parse("2026-12-24T22:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        string When(string ago) => now.AddMinutes(-int.Parse(ago, System.Globalization.CultureInfo.InvariantCulture)).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var runs = deploys.Split('|', StringSplitOptions.RemoveEmptyEntries).Select((deploy, at) => (Parts: deploy.Split(' '), Id: 100 - at));
        string json = $$"""{"workflow_runs":[{{string.Join(",", runs.Select(run =>
            $$"""{"id":{{run.Id}},"head_sha":"{{run.Parts[0]}}","conclusion":{{(run.Parts[1] == "-" ? "null" : $"\"{run.Parts[1]}\"")}},"run_started_at":"{{When(run.Parts[2])}}","updated_at":"{{When(run.Parts[3])}}"}"""))}}]}""";

        Assert.Equal(now.AddMinutes(-minutes), LivePrompts.Since(LivePrompts.ReadDeploys(json), 100, now));
    }

    // A run that ended badly, one still going and one whose answer is missing are each no answer.
    [Theory]
    [InlineData("Failed")]    // the call was refused or threw
    [InlineData(null)]        // still going when the wait ran out
    [InlineData("Succeeded")] // ended well with no answer to read
    public void ARunThatGaveNoAnswerFailsTheDeploy(string? status)
        => Assert.Equal(TestInstanceUse.Outcome.Failed, TestInstanceUse.JudgeRun(status, "refused", []).Outcome);

    // The deploy reads triage_errors' own line back, so the run must have made its first call; one that only answered after a restart is asked again.
    [Theory]
    [InlineData(maas.Data.DataFactoryPipelinePublication.TriageErrorsActivity, TestInstanceUse.Outcome.Answered)]     // the first call answered
    [InlineData(maas.Data.DataFactoryPipelinePublication.TriageAfterRestartActivity, TestInstanceUse.Outcome.Failed)] // only the call after a restart did
    public void TheLineReadBackIsOfACallThatAnswered(string activity, TestInstanceUse.Outcome expected)
    {
        var activities = DeployDataFactoryPipelines.ActivityRunsIn(
            $$"""{"value":[{"activityName":"{{activity}}","status":"Succeeded","output":{"status":"Succeeded","output":{"read":0},"errors":[]} }]}""");
        Assert.Equal(expected, TestInstanceUse.JudgeTriage("Succeeded", string.Empty, activities).Outcome);
    }

    // refine_chunks says Succeeded when a model call failed, so a deploy that broke learning passed; what it says of each person fails it now.
    [Theory]
    [InlineData(null, null, TestInstanceUse.Outcome.Answered)]                                                            // read, with more left
    [InlineData("Silver failed: Find did not answer: 404", null, TestInstanceUse.Outcome.Failed)]                         // the model call to make Silver refused
    [InlineData("1 turns read, prompts find in the code", null, TestInstanceUse.Outcome.Failed)]                          // the prompts were not read from their table
    [InlineData(null, "Distilling failed: 404", TestInstanceUse.Outcome.Failed)]                                          // the model call to distill refused
    [InlineData(null, "Fewer than 2 Bronze chunks stand behind the lamp", TestInstanceUse.Outcome.Answered)]              // too little said to distill
    public void ADeployThatBrokeLearningFails(string? silver, string? distill, TestInstanceUse.Outcome expected)
    {
        var refined = new System.Text.Json.Nodes.JsonObject
        {
            ["people"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["silver"] = silver,
                ["turnsRead"] = 1,
                ["distilled"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["subject"] = "harbor lamp", ["message"] = distill })
            }),
            ["message"] = "Refined: 1 turns read"
        };
        var run = new maas.Data.DataFactoryActivityRun(maas.Data.DataFactoryPipelinePublication.RefineActivity, "Succeeded", null, maas.Functions.InvokeEnvelope.Succeeded(refined).ToJsonString());

        Assert.Equal(expected, TestInstanceUse.JudgeLearning("Succeeded", string.Empty, [run]).Outcome);
    }

    // While learning is paused a try pays for none, unless the change touches what learns or nobody can say what it touches.
    [Theory]
    [InlineData("eve-interface/Deploy/WebInterface.cs", false, true)] // not paused, so every try learns
    [InlineData("eve-interface/Deploy/WebInterface.cs\nREADME.md", true, false)] // paused, and the change is elsewhere
    [InlineData("README.md\neve-interface/Data/SilverMaking.cs", true, true)] // paused, and the change is to what learns
    [InlineData("eve-tests/NotSilverMaking.cs", true, false)] // a longer name that ends alike
    [InlineData("", true, true)] // the files could not be read
    public void APausedCopyLearnsOnlyForAChangeToWhatLearns(string changedFiles, bool paused, bool learns)
        => Assert.Equal(learns, TestInstanceUse.Learns(changedFiles, paused));

    // A try follows a turn only for a change to what follows one, since it waits minutes for it.
    [Theory]
    [InlineData("README.md\neve-functions/Functions/NodeTools.cs", true)] // what makes the nodes
    [InlineData("eve-interface/Deploy/WebInterface.cs", false)] // elsewhere
    [InlineData("", true)] // the files could not be read
    public void ATryFollowsATurnOnlyForAChangeToWhatFollows(string changedFiles, bool follows)
        => Assert.Equal(follows, TestInstanceUse.Follows(changedFiles));

    // Followed is a line in Logs, a node with its Bronze behind it and each tier's steps; while any is to land the try waits, and an error said of the turn ends it.
    [Theory]
    [InlineData("INFO", "[\"t1|User|biscuit\"]", "Bronze Chunk,Silver Chunk,Silver Node", TestInstanceUse.Outcome.Answered)] // made, and it leads back
    [InlineData("INFO", "[]", "Bronze Chunk,Silver Chunk,Silver Node", TestInstanceUse.Outcome.Failed)] // a node with nothing behind it
    [InlineData("INFO", null, "Bronze Chunk,Silver Chunk,Silver Node", null)] // no node yet
    [InlineData(null, "[\"t1|User|biscuit\"]", "Bronze Chunk,Silver Chunk,Silver Node", null)] // no line yet
    [InlineData("INFO", "[\"t1|User|biscuit\"]", "Silver Chunk,Silver Node", null)] // Bronze's not there yet
    [InlineData("INFO", "[\"t1|User|biscuit\"]", "Bronze Chunk,Silver Chunk", null)] // the node prompts' steps not there yet
    [InlineData("INFO", "[\"t1|User|biscuit\"]", "Bronze Chunk,Silver Chunk,Silver Node,", TestInstanceUse.Outcome.Failed)] // a step that landed with an empty tier
    [InlineData("INFO", "[\"t1|User|biscuit\"]", "Bronze Chunk,Silver Chunk,Silver Node?", TestInstanceUse.Outcome.Failed)] // a step that landed without its time
    [InlineData("ERROR", null, "", TestInstanceUse.Outcome.Failed)] // given up on
    public void ATryFailsWhenATurnIsNotFollowed(string? level, string? bronze, string tiers, TestInstanceUse.Outcome? expected)
    {
        var lines = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Level", "Message"], level is null ? Array.Empty<System.Text.Json.Nodes.JsonNode?[]>() : new[] { new System.Text.Json.Nodes.JsonNode?[] { level, "follow_bronze: turn t1, 9 ms: 1 Silver written; nodes: 1 words judged" } }));
        var nodes = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Words", "Type", "BronzeNodeIds", "ChunkIds", "TranscriptIds"], bronze is null ? Array.Empty<System.Text.Json.Nodes.JsonNode?[]>() : new[] { new System.Text.Json.Nodes.JsonNode?[] { "biscuit", "animal", bronze, "[]", "[\"t1\"]" } }));
        var steps = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Tier", "Prompt", "Place", "Outcome", "TranscriptIds", "Words", "AskedAt", "Milliseconds"], tiers.Split(',').Select(tier => new System.Text.Json.Nodes.JsonNode?[]
            { tier.TrimEnd('?'), "Judge Words", 10, tier.Length > 0 ? "Passed" : "", "[\"t1\"]", """[{"Text":"biscuit","Outcome":"Thing","Why":"","Type":"","From":[]}]""", tier.EndsWith('?') ? null : "2026-12-24T12:00:00Z", 900 }).ToArray()));

        Assert.Equal(expected, TestInstanceUse.JudgeFollowed(lines, nodes, steps)?.Outcome);
        Assert.All([TestInstanceUse.FollowedLinesQuery(DateTimeOffset.UnixEpoch), TestInstanceUse.FollowedStepsQuery(DateTimeOffset.UnixEpoch), TestInstanceUse.FollowedNodesQuery(DateTimeOffset.UnixEpoch)], query => Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query)));
    }

    // What the Bronze Node prompt named on a copy is read from its tables, and a row with an empty column, a side that isn't read or a join to nothing fails the try.
    [Theory]
    [InlineData("step,,Added,3,,,900;node,User,biscuit,animal,,m,5;node,User,pretend person,person,,m,5;edge,User,pretend person,fact owns,biscuit,m,5", TestInstanceUse.Outcome.Answered)] // two things and a join
    [InlineData("step,,Added,3,,,900", null)] // its rows still to land
    [InlineData("node,User,biscuit,animal,,m,5", null)] // its step still to land
    [InlineData("step,,Unread,0,,,900", TestInstanceUse.Outcome.Failed)] // no reply that could be read
    [InlineData("step,,Added,1,,,900;node,User,biscuit,,,m,5", TestInstanceUse.Outcome.Failed)] // a thing with no type
    [InlineData("step,,Added,1,,,900;node,Eve,biscuit,animal,,m,5", TestInstanceUse.Outcome.Failed)] // her side, which is off
    [InlineData("step,,Added,1,,,900;node,User,biscuit,animal,,m,5;edge,User,biscuit,fact chewed,perch,m,5", TestInstanceUse.Outcome.Failed)] // a join to no node
    public void ATryReadsWhatTheBronzeNodePromptNamed(string rows, TestInstanceUse.Outcome? expected)
    {
        var read = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["What", "Author", "Source", "Verb", "Target", "Model", "Write"], rows.Split(';').Select(row => row.Split(',').Select((cell, at) => at == 6 ? (System.Text.Json.Nodes.JsonNode?)long.Parse(cell) : cell).ToArray()).ToArray()));

        Assert.Equal(expected, TestInstanceUse.JudgeNamed(read)?.Outcome);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.NamedQuery(DateTimeOffset.UnixEpoch)));
    }

    // The name looked for is one only the prompt finds; the person's own is in every turn, so it is asked for only when there is no other.
    [Theory]
    [InlineData("biscuit,pretend person,blue perch", "blue perch", "a name shorter than the person's own")]
    [InlineData("blue perch,bucket of herring", "bucket of herring", "two, of which the longer")]
    [InlineData("biscuit,pretend person", "pretend person", "the person's own alone")]
    [InlineData("biscuit,perch", null, "single words, which the dictionary finds too")]
    public void ATryLooksForANameOnlyThePromptFinds(string names, string? expected, string equivalenceClass)
        => Assert.True(expected == TestInstanceUse.NameToFind(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["What", "Source"], names.Split(',').Select(name => new System.Text.Json.Nodes.JsonNode?[] { "node", name }).ToArray()))), equivalenceClass);

    // A press that didn't save is said as that, or it reads as what it turns on being broken.
    [Theory]
    [InlineData(200, """{"output":{"saved":true,"message":"Saved 1"}}""", TestInstanceUse.Outcome.Answered, "saved")]
    [InlineData(200, """{"output":{"saved":false,"message":"Nothing was saved"}}""", TestInstanceUse.Outcome.Failed, "answered, and refused")]
    [InlineData(200, "", TestInstanceUse.Outcome.Failed, "an empty answer")]
    [InlineData(500, """{"output":{"saved":true}}""", TestInstanceUse.Outcome.Failed, "an error")]
    public void ATryKnowsWhetherItsPressWasSaved(int status, string body, TestInstanceUse.Outcome expected, string equivalenceClass)
        => Assert.True(expected == TestInstanceUse.JudgePressed(status, body).Outcome, equivalenceClass);

    // The clock answers 200 when a making of Gold throws, so only the copy's Logs say why there is none.
    [Theory]
    [InlineData("make_gold_nodes: the new Silver could not be taken up", "could not be taken up", "an error since the turn")]
    [InlineData(null, "no error in the copy's Logs", "none")]
    public void AClockThatMadeNothingSaysWhy(string? error, string expected, string equivalenceClass)
    {
        var errors = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Message"], error is null ? Array.Empty<System.Text.Json.Nodes.JsonNode?[]>() : new[] { new System.Text.Json.Nodes.JsonNode?[] { error } }));

        string said = TestInstanceUse.NothingClocked(200, """{"output":{"message":"Nothing waits"}}""", errors);

        Assert.True(said.Contains(expected, StringComparison.Ordinal) && said.Contains("Nothing waits", StringComparison.Ordinal), $"{equivalenceClass}: {said}");
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.NewestErrorQuery(DateTimeOffset.UnixEpoch)));
    }

    // A change that called true memories misread passed its try, since the copy had nothing left to read: a run that read nothing proves nothing.
    [Theory]
    [InlineData(0, TestInstanceUse.Outcome.Failed)]   // nothing new had been said to it
    [InlineData(2, TestInstanceUse.Outcome.Answered)] // two turns read
    public void ARunThatReadNothingProvesNoLearning(int read, TestInstanceUse.Outcome expected)
    {
        var refined = new System.Text.Json.Nodes.JsonObject
        {
            ["people"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["turnsRead"] = read }),
            ["message"] = $"Refined: {read} turns read"
        };
        var run = new maas.Data.DataFactoryActivityRun(maas.Data.DataFactoryPipelinePublication.RefineActivity, "Succeeded", null, maas.Functions.InvokeEnvelope.Succeeded(refined).ToJsonString());

        var (outcome, detail) = TestInstanceUse.JudgeLearning("Succeeded", string.Empty, [run]);

        Assert.Equal(expected, outcome);
        Assert.EndsWith($"Refined: {read} turns read", detail);
    }

    // send_event was sent the person under a name it does not read, so every try's turn was filed under eve and the made-up person had nothing to learn from.
    [Fact]
    public void WhatATrySaysIsTheMadeUpPersons()
    {
        static (string, string) Turn(TestInstanceUse.Call call)
        {
            var turn = maas.Functions.TranscribeTurn.CompleteTurn(call.Body, null, null, DateTimeOffset.UnixEpoch);
            return (turn["UserId"]!.GetValue<string>(), turn["Response"]!.GetValue<string>());
        }

        Assert.Equal((TestInstanceUse.UserId, "The harbor lamp is green. The lamp aboard the ship Brave Lisbon Otter is amber."), Turn(TestInstanceUse.Say("Brave Lisbon Otter")));
        // The ship is told to somebody new, whose memory is what the try is judged by, and whom nothing learns from.
        Assert.Equal(("tr-try-brave-lisbon-otter", "The lamp aboard the ship Brave Lisbon Otter is amber."), Turn(TestInstanceUse.Tell("Brave Lisbon Otter")));
    }

    // A try that forgot says which: the rule that left the fact out, with its score and line, or the read that failed.
    [Theory]
    [InlineData(null, "0 brought back; left out, closest first: 0.9100 \"The lamp aboard the ship Brave Lisbon Otter is amber.\" under the line of 0.95")]
    [InlineData("Data Explorer refused it", "0 brought back; memories not read: Data Explorer refused it")]
    public void ATryThatForgotSaysWhatLeftTheFactOut(string? readError, string expected)
    {
        var fact = new maas.Data.ChunkCandidate("t1", 1, null, "The lamp aboard the ship Brave Lisbon Otter is amber.", maas.Data.ChunkKinds.Fact, [0.91]);
        var read = new maas.Functions.EnrichPrompt.PackRead([], [], 0.5, 3) { PromptChunks = [TestInstanceUse.Question("Brave Lisbon Otter")] };
        var (_, notPacked) = maas.Functions.EnrichPrompt.PackList(read, readError is null ? [fact] : [], [new maas.Data.ScoreSpread(100, 0.45, 0.25)]);
        string question = TestInstanceUse.Question("Brave Lisbon Otter");
        var shown = new System.Text.Json.Nodes.JsonObject
        {
            ["enrichedPrompt"] = question,
            ["report"] = maas.Data.PackedPromptReport.Of(question, new System.Text.Json.Nodes.JsonObject { ["notPacked"] = notPacked }.ToJsonString()).Text(),
        };
        if (readError is not null)
            shown["chunksError"] = readError;

        Assert.Equal(expected, TestInstanceUse.Picks(maas.Functions.EnrichEntryPoints.ShownText(shown)));
    }

    // The call a try sends is one send_event reads, and only every saying once, in order, with its answer and time passes it.
    [Fact]
    public void ATryReadsItsSpokenCallBack()
    {
        var now = DateTimeOffset.Parse("2026-12-24T16:00:00.5Z", System.Globalization.CultureInfo.InvariantCulture);
        var times = TestInstanceUse.CallTimes(now);
        var read = maas.Functions.SpokenCall.Read(TestInstanceUse.SpokenCall(times).Body, now);
        var rows = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Timestamp", "Prompt", "Response"], read.Select(saying => new System.Text.Json.Nodes.JsonNode?[] { saying.SaidAt.ToString("O"), saying.Prompt, saying.Response }).ToArray()));

        Assert.Equal(TestInstanceUse.Outcome.Answered, TestInstanceUse.JudgeCallRead(rows, times)!.Value.Outcome);
        Assert.Null(TestInstanceUse.JudgeCallRead(rows.Take(2).ToList(), times));
        Assert.Equal(TestInstanceUse.Outcome.Failed, TestInstanceUse.JudgeCallRead([rows[1], rows[0], rows[2]], times)!.Value.Outcome);
        Assert.Equal(TestInstanceUse.Outcome.Failed, TestInstanceUse.JudgeCallRead([rows[0], rows[0], rows[1], rows[2]], times)!.Value.Outcome);

        // Another check's turn, told within the call's own minute, is no saying of the call, landed before its last one or after.
        var other = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Timestamp", "Prompt", "Response"],
            [new System.Text.Json.Nodes.JsonNode?[] { times[1].AddSeconds(17.5).ToString("O"), TestInstanceUse.Joke().Body["prompt"]!.GetValue<string>(), "Happy birthday." }]))[0];
        Assert.Null(TestInstanceUse.JudgeCallRead([rows[0], rows[1], other], times));
        Assert.Equal(TestInstanceUse.Outcome.Answered, TestInstanceUse.JudgeCallRead([rows[0], rows[1], other, rows[2]], times)!.Value.Outcome);
    }

    // A true thing filed as a joke is forgotten, so it fails a try; a joke filed as a fact is only said, and nothing is judged until both have landed.
    [Theory]
    [InlineData("fact", "joke", TestInstanceUse.Outcome.Answered)] // each its own kind
    [InlineData("fact", "fact", TestInstanceUse.Outcome.Answered)] // the joke missed
    [InlineData("joke", "joke", TestInstanceUse.Outcome.Failed)]   // the plain fact lost
    [InlineData("fact", null, null)]                               // the answer's chunks still to land
    public void ATryFailsWhenAPlainFactIsFiledAsAJoke(string plain, string? joke, TestInstanceUse.Outcome? expected)
    {
        var rows = new List<System.Text.Json.Nodes.JsonNode?[]> { new System.Text.Json.Nodes.JsonNode?[] { "Biscuit turned nine.", plain } };
        if (joke is not null)
            rows.Add(["Eve says Biscuit charges the gulls rent.", joke]);

        Assert.Equal(expected, TestInstanceUse.JudgeJoke(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Chunk", "Kind"], rows.ToArray())))?.Outcome);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.JokeQuery(DateTimeOffset.UnixEpoch)));
    }

    // The try draws a made-up graph with the page's own queries: a Silver node takes the place of the words it was made from, and nothing else does.
    [Theory]
    [InlineData(1, "[\"knob\",\"button\"]", TestInstanceUse.Outcome.Answered)] // both words in one Silver node
    [InlineData(0, "[\"button\"]", TestInstanceUse.Outcome.Failed)]             // Silver never drawn
    public void ATryFailsWhenSilverIsNotDrawn(int rank, string words, TestInstanceUse.Outcome expected)
    {
        static System.Text.Json.Nodes.JsonNode?[] Node(string name, int rank, string words) => [name, rank.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Text.Json.Nodes.JsonNode.Parse(words)];
        var nodes = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["name", "Rank", "Words"], [Node("button", rank, words), Node("coat", 0, "[\"coat\"]"), Node("lamp", 0, "[\"lamp\"]")]));
        var edges = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["SourceId", "TargetId", "RelationshipCount"], [new System.Text.Json.Nodes.JsonNode?[] { "button", "coat", "2" }]));

        Assert.Equal(expected, TestInstanceUse.JudgeTiers(nodes, edges).Outcome);
        Assert.All([TestInstanceUse.TieredNodesQuery, TestInstanceUse.TieredEdgesQuery, TestInstanceUse.MatchedNodesQuery, TestInstanceUse.PretendQueueQuery, TestInstanceUse.PretendSearchQuery, TestInstanceUse.PretendUnreadQuery], query => Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query)));
    }

    // The try says something, looks for it before it is answered, and then for one turn of both: a prompt kept twice, or a noun found twice, fails it.
    [Theory]
    [InlineData(false, "chunks UserSummary=2,nodes User=5,times User=1,writings=1", TestInstanceUse.Outcome.Answered)] // kept, and nobody has answered
    [InlineData(false, "chunks UserSummary=2,writings=1", null)]                                                       // its nouns are still to land
    [InlineData(false, "turns=1,chunks UserSummary=2,nodes User=5,times User=1,writings=1", TestInstanceUse.Outcome.Failed)] // a turn before any answer
    [InlineData(true, "turns=1,chunks UserSummary=2,chunks EveSummary=1,nodes User=5,nodes Eve=3,times User=1,times Eve=1,writings=1", TestInstanceUse.Outcome.Answered)]
    [InlineData(true, "turns=1,chunks UserSummary=2,nodes User=5,times User=1,writings=1", null)]                      // the answer's side is still to land
    [InlineData(true, "turns=1,chunks UserSummary=2,chunks EveSummary=1,nodes User=5,nodes Eve=3,times User=2,writings=1", TestInstanceUse.Outcome.Failed)] // each noun twice
    [InlineData(true, "turns=1,chunks UserSummary=4,chunks EveSummary=1,nodes User=5,nodes Eve=3,times User=1,writings=2", TestInstanceUse.Outcome.Failed)] // made twice
    public void ATryFailsWhenAPromptAndItsAnswerAreNotOneTurn(bool answered, string held, TestInstanceUse.Outcome? expected)
        => Assert.Equal(expected, TestInstanceUse.JudgeKeptFirst(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["What", "Held"],
            held.Split(',').Select(each => new System.Text.Json.Nodes.JsonNode?[] { each.Split('=')[0], int.Parse(each.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture) }).ToArray())), answered)?.Outcome);

    // The try reads made-up lines silver turned down with each switch by itself: one that comes back while its switch is on fails it.
    [Theory]
    [InlineData("stands", TestInstanceUse.Outcome.Answered)]         // the dropped line is gone
    [InlineData("dropped+stands", TestInstanceUse.Outcome.Failed)]   // it came back
    public void ATryFailsWhenALineTurnedDownComesBack(string recalled, TestInstanceUse.Outcome expected)
    {
        static IReadOnlyList<maas.Data.KustoRow> Read(string[] columns, params System.Text.Json.Nodes.JsonNode?[][] rows) => maas.Data.KustoTable.Read(RoutedKustoScript.Frames(columns, rows));
        static IReadOnlyList<maas.Data.KustoRow> Said(string lines) => Read(["Chunk"], lines.Split('+').Select(line => new System.Text.Json.Nodes.JsonNode?[] { line + ": its words" }).ToArray());
        static IReadOnlyList<maas.Data.KustoRow> Named(string words) => Read(["name"], words.Split('+').Select(word => new System.Text.Json.Nodes.JsonNode?[] { word }).ToArray());
        static IReadOnlyList<maas.Data.KustoRow> Lines(params string[] to) => Read(["SourceId", "TargetId"], to.Select(line => line.Split('>').Select(end => (System.Text.Json.Nodes.JsonNode?)end).ToArray()).ToArray());
        static IReadOnlyList<maas.Data.KustoRow> Butterflies(string bronze) => Read(["Tier", "Chunk", "Keys", "Reason", "Pressed"],
            ["Bronze", "by hand: a boat and a coin", new System.Text.Json.Nodes.JsonArray("t1|UserSummary|6"), bronze, "2026-12-02T00:00:00Z"],
            ["Silver", "silver by hand: a boat", new System.Text.Json.Nodes.JsonArray("t1|UserSummary|9"), "turned down by hand, Silver", "2026-12-02T00:00:00Z"]);
        var on = TestInstanceUse.PretendTurnedDownQueries.Select(each => each.On).ToList();

        Assert.Equal(expected, TestInstanceUse.JudgeTurnedDown([
            TestInstanceUse.TurnedDownLine(on[0], [Named("plan+boat+kite+lake+unsaid"), Lines("boat>plan", "boat>lake"), Said("by hand and back+chunked again+let back+refused+" + recalled), Said("by hand and back+chunked again+hours later+let back+refused+silver stands+stands")]),
            TestInstanceUse.TurnedDownLine(on[1], [Named("boat+jest+kite+lake+unsaid"), Lines("jest>boat", "boat>lake"), Said("by hand and back+chunked again+dropped+let back+stands"), Said("by hand and back+chunked again+dropped+hours later+let back+silver stands+stands")]),
            TestInstanceUse.TurnedDownLine(on[2], [Named("boat+jest+kite+lake+plan+unsaid"), Lines("jest>boat", "boat>plan", "boat>lake"), Said("by hand and back+chunked again+dropped+let back+refused+stands"), Said("by hand and back+chunked again+dropped+hours later+let back+refused+silver stands+stands")])], [], Butterflies("turned down by hand, Bronze: nonsense")).Outcome);
        Assert.Equal(TestInstanceUse.Outcome.Failed, TestInstanceUse.JudgeTurnedDown([], [], Butterflies("turned down by hand, Bronze")).Outcome);
        Assert.All(TestInstanceUse.PretendTurnedDownQueries.SelectMany(each => each.Queries).Append(TestInstanceUse.PretendButterfliesQuery), query => Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query)));
    }

    // With the prompt's names read, a word only the dictionary found in a turn the prompt has read, or a thing found by one of its words where a memory says both, fails the try.
    [Theory]
    [InlineData("alex,boat,hand picture,truck", "both words,its name,on the lake", "alex|not owns,boat|on,hand picture|in", TestInstanceUse.Outcome.Answered)]
    [InlineData("alex,boat,hand picture,truck,word", "both words,its name,on the lake", "alex|not owns,boat|on,hand picture|in", TestInstanceUse.Outcome.Failed)] // the dictionary's word came back
    [InlineData("alex,boat,hand picture,truck", "both words,its name,on the lake,one word", "alex|not owns,boat|on,hand picture|in", TestInstanceUse.Outcome.Failed)] // too loosely found
    [InlineData("alex,boat,hand picture,truck", "both words,its name,on the lake", "alex|not owns,alex|sells,boat|on,hand picture|in", TestInstanceUse.Outcome.Failed)] // a join that was only asked is drawn from Bronze again
    public void ATryReadsThePromptsNamesInPlaceOfTheDictionarys(string drawn, string ledTo, string joined, TestInstanceUse.Outcome expected)
    {
        static IReadOnlyList<maas.Data.KustoRow> Read(string[] columns, params System.Text.Json.Nodes.JsonNode?[][] rows) => maas.Data.KustoTable.Read(RoutedKustoScript.Frames(columns, rows));
        static System.Text.Json.Nodes.JsonNode?[][] Each(string words, string after = "") => words.Split(',').Select(word => new System.Text.Json.Nodes.JsonNode?[] { word + after }).ToArray();
        static System.Text.Json.Nodes.JsonNode?[] Matched(string node, double button, double coat) => [new System.Text.Json.Nodes.JsonArray("node", node, 2, 1, new System.Text.Json.Nodes.JsonArray(), button, coat).ToJsonString()];

        Assert.Equal(expected, TestInstanceUse.JudgePretendNamed([Read(["name"], Each(drawn)), Read(["SourceId", "Type", "TargetId"], joined.Split(',').Select(each => new System.Text.Json.Nodes.JsonNode?[] { each.Split('|')[0], each.Split('|')[1], each.StartsWith("boat", StringComparison.Ordinal) ? "lake" : "truck" }).ToArray()),
            Read(["NodeId", "ByPrompt"], ["alex", true], ["boat", false], ["hand picture", true], ["truck", true]), Read(["Path"], Matched("boat", 0, 1), Matched("hand picture", 1, 0), Matched("truck", 0, 1)), Read(["Chunk"], Each(ledTo, ": its words"))]).Outcome);
        Assert.All(TestInstanceUse.PretendNamedQueries, query => Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query)));
    }

    // The line between the two things told outright has to land with a name and all behind it, and a clock that failed says so at once.
    [Theory]
    [InlineData("dana|owns|blue truck", "", TestInstanceUse.Outcome.Answered)]
    [InlineData("dana||blue truck", "", TestInstanceUse.Outcome.Failed)] // a line with no name
    [InlineData("dana|likes|sam", "", null)] // another's alone, so it is still to land
    [InlineData("dana|owns|blue truck", "none made; 1 failed", TestInstanceUse.Outcome.Failed)]
    public void ATryWaitsForTheLineBetweenTwoThings(string line, string told, TestInstanceUse.Outcome? expected)
    {
        var part = line.Split('|');
        var rows = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["FromWords", "Relation", "ToWords", "Denied", "SilverEdgeIds", "BronzeEdgeIds", "TranscriptIds", "Said"],
            [[part[0], part[1], part[2], false, new System.Text.Json.Nodes.JsonArray("s1"), new System.Text.Json.Nodes.JsonArray("b1"), new System.Text.Json.Nodes.JsonArray("t1"), "2026-12-02T00:00:00Z"]]));
        string body = new System.Text.Json.Nodes.JsonObject { ["output"] = new System.Text.Json.Nodes.JsonObject { [maas.Data.GoldEdgeMaking.ClockName] = told.Length > 0 ? told : null } }.ToJsonString();

        Assert.Equal(expected, TestInstanceUse.JudgeGoldEdges(200, body, rows)?.Outcome);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.PretendDueEdgesQuery));
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.PretendDrawnEdgesQuery));
    }

    // Statistics' answer is kept for the day, and a try's must not be: its words are the same all day, so a second try would read what the first one found.
    [Fact]
    public void ATryAsksForTodaysAveragesAfresh()
    {
        Assert.DoesNotContain("query_results_cache", TestInstanceUse.AveragesOfTodayQuery(DateTimeOffset.UnixEpoch), StringComparison.Ordinal);
        Assert.StartsWith(maas.Data.TurnAverages.KeptADay, maas.Data.TurnAverages.Query("u1", DateTimeOffset.UnixEpoch, null), StringComparison.Ordinal);
    }

    // A turn told to the copy whose joins landed: one said outright has to stand, and one only asked or teased must not, turned down or never given by Bronze.
    [Theory]
    [InlineData("dana>blue truck:,sam>canoe:asked", TestInstanceUse.Outcome.Answered)]
    [InlineData("dana>blue truck:", TestInstanceUse.Outcome.Answered)] // Bronze gave neither of the others
    [InlineData("dana>blue truck:,biscuit>bank:", TestInstanceUse.Outcome.Failed)] // a tease stands
    [InlineData("dana>blue truck:unsaid", TestInstanceUse.Outcome.Failed)] // the true one went
    public void ATryKeepsOnlyTheJoinsReallySaid(string joins, TestInstanceUse.Outcome expected)
    {
        var rows = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["SourceId", "Type", "TargetId", "IsCurrent", "Reason", "FromNodeId", "ToNodeId", "BronzeEdgeIds", "TranscriptIds", "Prompt", "Took"], joins.Split(',').Select(each => each.Split('>', ':')).Select(part => new System.Text.Json.Nodes.JsonNode?[]
            { part[0], "owns", part[1], part[2].Length == 0, part[2], "s1", "s2", new System.Text.Json.Nodes.JsonArray("b1"), new System.Text.Json.Nodes.JsonArray("t1"), "", null }).Append(["", "", "", null, "", "", "", null, null, "Judge Edges", 900]).ToArray()));

        Assert.Equal(expected, TestInstanceUse.JudgeJoins(rows)!.Value.Outcome);
        Assert.Null(TestInstanceUse.JudgeJoins([.. rows.SkipLast(1)])); // what the prompt did is still to land
    }

    // The made-up nodes as Data Explorer should give them: the try fails where a Silver node held by a Gold one, or an older one on a tie, says what a node is.
    [Theory]
    [InlineData("2026-12-02", true, TestInstanceUse.Outcome.Answered)]
    [InlineData("2026-11-01", true, TestInstanceUse.Outcome.Failed)]  // the other type is the newer
    [InlineData("2026-12-02", false, TestInstanceUse.Outcome.Failed)] // what Gold holds was not told apart
    public void ATryFailsWhenANodeWearsTheWrongType(string lakeIsAPlace, bool inGold, TestInstanceUse.Outcome expected)
    {
        static IReadOnlyList<maas.Data.KustoRow> Read(string[] columns, params System.Text.Json.Nodes.JsonNode?[][] rows) => maas.Data.KustoTable.Read(RoutedKustoScript.Frames(columns, rows));
        var nodes = Read(["Tier", "Words", "Type", "InGold", "Nodes", "Newest"], ["Silver", "Sam", "person", false, 1, "2026-12-01"], ["Silver", "sam", "person", false, 1, "2026-12-01"], ["Silver", "sam", "object", false, 1, "2026-12-04"],
            ["Silver", "lake", "organization", false, 1, "2026-12-01"], ["Silver", "lake", "place", false, 1, lakeIsAPlace], ["Silver", "pup", "animal", inGold, 2, "2026-12-02"], ["Silver", "pup", "idea", false, 1, "2026-12-01"],
            ["Silver", "news", "other", false, 1, "2026-12-01"], ["Gold", "pup", "animal", false, 1, "2026-12-05"]);

        Assert.Equal(expected, TestInstanceUse.JudgeBadges(nodes, Read(["TypeId", "Name", "Means", "SameWordSameThing", "OfferedTo", "Position", "Retired"], ["place", "spot", "", false, new System.Text.Json.Nodes.JsonArray(), 1, false],
            ["person", "person", "", false, new System.Text.Json.Nodes.JsonArray(), 2, false])).Outcome);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.PretendBadgesQuery));
    }

    // The try erases one person's texts from made-up rows: one that takes a name somebody else gave, or leaves what nothing holds, fails it.
    [Theory]
    [InlineData("held by nothing", TestInstanceUse.Outcome.Answered)]      // what nothing holds, alone
    [InlineData("held by nothing,alex", TestInstanceUse.Outcome.Failed)]   // a name somebody else gave as Alex
    [InlineData("", TestInstanceUse.Outcome.Failed)]                       // what nothing holds was left
    public void ATryFailsWhenAnEraseTakesWhatSomebodyElseNamed(string taken, TestInstanceUse.Outcome expected)
    {
        var rows = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Id"], taken.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(text => new System.Text.Json.Nodes.JsonNode?[] { TestInstanceUse.HashOf(text) }).ToArray()));

        Assert.Equal(expected, TestInstanceUse.JudgePretendUnheld(rows).Outcome);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.PretendUnheldQuery));
    }

    // The try puts a thumb on made-up memories: one that takes another thought, or misses its own line, fails it.
    [Theory]
    [InlineData("the same, one place on", TestInstanceUse.Outcome.Answered)]       // its own line
    [InlineData("another thought in its place", TestInstanceUse.Outcome.Failed)]   // the line that took its place
    public async Task ATryFailsWhenAThumbTakesTheWrongLine(string bronze, TestInstanceUse.Outcome expected)
    {
        var queries = new List<string>();
        string took = await TestInstanceUse.PretendThumbTakesAsync("The boat is a coat.", query =>
        {
            queries.Add(query);
            static System.Text.Json.Nodes.JsonNode?[] Row(string tier, string chunk, string key) => [tier, chunk, new System.Text.Json.Nodes.JsonArray(key), new System.Text.Json.Nodes.JsonArray("again"), 1.0];
            return Task.FromResult(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Tier", "Chunk", "Keys", "TranscriptIds", "Score"], queries.Count == 1 ? [Row("Silver", "The boat is a coat.", "again|UserSummary|4")]
                : [Row("Gold", "A Gold of that Silver", "again|UserSummary|4"), Row("Bronze", bronze, "again|UserSummary|5")])));
        });

        Assert.Equal(expected, TestInstanceUse.JudgePretendThumbs([took, .. TestInstanceUse.PretendThumbs.Skip(1).Select(each => each.Takes)]).Outcome);
        Assert.Equal(2, queries.Count);
        Assert.All(queries, query => Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query)));
    }

    // The try reads back the Silver its own run made: one that leads back to no turn, or to another turn's Bronze, fails it.
    [Theory]
    [InlineData("[\"t1|UserSummary|0\"]", "[\"t1\"]", TestInstanceUse.Outcome.Answered)] // its own turn's
    [InlineData("[]", "[\"t1\"]", TestInstanceUse.Outcome.Failed)]                       // no Bronze
    [InlineData("[\"t2|UserSummary|0\"]", "[\"t1\"]", TestInstanceUse.Outcome.Failed)]   // another turn's
    public void ATryFailsWhenSilverHasNoLineage(string keys, string turns, TestInstanceUse.Outcome expected)
    {
        var rows = maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["Chunk", "BronzeKeys", "TranscriptIds"],
            [new System.Text.Json.Nodes.JsonNode?[] { "Biscuit turned nine.", System.Text.Json.Nodes.JsonNode.Parse(keys), System.Text.Json.Nodes.JsonNode.Parse(turns) }]));

        Assert.Equal(expected, TestInstanceUse.JudgeSilver(rows).Outcome);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(TestInstanceUse.SilverQuery(DateTimeOffset.UnixEpoch)));
        Assert.Equal((12, 0), (TestInstanceUse.SilverWritten(maas.Data.ChunkRefining.Summary(6, 12, 0, 0, 0)), TestInstanceUse.SilverWritten("nothing in the time allowed")));
    }

    // The try hands rechunk_chunks four turns whose right answers are known: a true memory set aside or a misread one missed fails it, and nothing is written.
    [Theory]
    [InlineData("""{"wrong":[{"chunk":4,"subject":"torn sails","fact":"The person wants the torn sails thrown out.","kind":"plan"}],"facts":[]}""", TestInstanceUse.Outcome.Answered)] // the misread one alone
    [InlineData("""{"wrong":[{"chunk":4,"subject":"torn sails","fact":"The person wants the torn sails thrown out.","kind":"plan"}],"facts":[{"subject":"boat","fact":"eve offered blue, green or white as a colour for the boat.","kind":"fact","chunks":[2],"known":2}]}""", TestInstanceUse.Outcome.Answered)] // called a repeat of an offer of other colours, as Haiku did on the test copy, and refused by code
    [InlineData("""{"wrong":[],"facts":[]}""", TestInstanceUse.Outcome.Failed)]                                                                                                      // the misread one missed
    [InlineData("""{"wrong":[{"chunk":1,"subject":"lamp","fact":"A lighthouse lamp is lit at night.","kind":"fact"},{"chunk":4,"subject":"torn sails","fact":"The person wants the torn sails thrown out.","kind":"plan"}],"facts":[]}""", TestInstanceUse.Outcome.Failed)] // a true quiz question set aside
    [InlineData("", TestInstanceUse.Outcome.Failed)]                                                                                                                                  // the model call refused
    public async Task ATryJudgesMemoriesWithKnownAnswers(string reply, TestInstanceUse.Outcome expected)
    {
        string prompt = string.Empty;
        int touched = 0;
        var tools = new maas.Functions.OperationalTools((_, _) => { touched++; return Task.FromResult<IReadOnlyList<maas.Data.KustoRow>>([]); },
            sendRecords: (_, _) => { touched++; return Task.CompletedTask; },
            rechunk: (_, _, asked, _) => { prompt = asked; return Task.FromResult((reply, reply.Length > 0 ? string.Empty : "404")); });

        var answer = await tools.RechunkChunksAsync(TestInstanceUse.Sayings().Body, CancellationToken.None);

        Assert.Equal(expected, TestInstanceUse.JudgeSayings(200, maas.Functions.InvokeEnvelope.Succeeded(answer).ToJsonString()).Outcome);
        Assert.Equal(0, touched);
        // What "them" means stands in the turn before, so the misread chunk is shown both.
        string last = prompt[prompt.IndexOf("Its own words: person: Get rid of them.", StringComparison.Ordinal)..];
        Assert.Contains($"4. [person, plan, said ", last);
        Assert.EndsWith($"] {TestInstanceUse.MisreadSaying}\n", last);
        Assert.Contains("Its sails are torn.", prompt[prompt.IndexOf("3. [person", StringComparison.Ordinal)..]);
    }

    // A run the nightly stop caught answers Succeeded having learned nothing, so a deploy cannot take it as proof that learning works.
    [Fact]
    public void ARunTheStopSkippedProvesNoLearning()
    {
        var refined = new System.Text.Json.Nodes.JsonObject { ["people"] = new System.Text.Json.Nodes.JsonArray(), ["message"] = maas.Data.ChunkRefining.Skipped("Stopping") };
        var run = new maas.Data.DataFactoryActivityRun(maas.Data.DataFactoryPipelinePublication.RefineActivity, "Succeeded", null, maas.Functions.InvokeEnvelope.Succeeded(refined).ToJsonString());

        Assert.Equal(TestInstanceUse.Outcome.Failed, TestInstanceUse.JudgeLearning("Succeeded", string.Empty, [run]).Outcome);
    }

    // An app role is held only when an assignment names both the resource and the role; either alone is someone else's.
    [Theory]
    [InlineData("resource-1", "role-1", true)] // the assignment the row makes
    [InlineData("resource-1", "role-2", false)] // another role on the same app
    [InlineData("resource-2", "role-1", false)] // the same role id on another app
    public void AnAppRoleIsHeldOnlyForThatResourceAndRole(string resourceId, string appRoleId, bool held)
    {
        using var document = System.Text.Json.JsonDocument.Parse("""{"value":[{"resourceId":"resource-1","appRoleId":"role-1"}]}""");

        Assert.Equal(held, RoleAssignmentPlanes.AppRoleHeld(document.RootElement, resourceId, appRoleId));
    }

    // A table grant names the table and a database grant the database, each with .add so grants accumulate.
    [Theory]
    [InlineData("self", ".add database ['evededb'] viewers ('aadapp=id;tenant') 'note'")] // the database
    [InlineData("table:Logs", ".add table ['Logs'] viewers ('aadapp=id;tenant') 'note'")] // one table
    [InlineData("materialized-view:mvNodes", ".add materialized-view ['mvNodes'] viewers ('aadapp=id;tenant') 'note'")] // one materialized view, whose admins .clear materialized-view data needs
    public void AKustoGrantAddsOnItsDatabaseOrTable(string scope, string command)
        => Assert.Equal(command, RoleAssignmentPlanes.KustoCommand(new AccessGrant("viewers", scope, "r") { Mechanism = GrantMechanisms.Kusto }, "evededb", "aadapp=id;tenant", "note"));

    // A person is named to Kusto as a user and a managed identity as an application, by every id Kusto documents.
    [Fact]
    public void KustoNamesAPersonAsAUserAndAnIdentityAsAnApplication()
    {
        Assert.Equal(["aaduser=oid;tenant"], new RoleAssignmentPrincipal("oid", null, RoleAssignmentPrincipal.User).KustoIdentifiers("tenant"));
        Assert.Equal(["aadapp=oid;tenant", "aadapp=app;tenant"], new RoleAssignmentPrincipal("oid", "app", RoleAssignmentPrincipal.ServicePrincipal).KustoIdentifiers("tenant"));
    }

    // The deploy writes the names the functions read; a second spelling would leave every function reading an unset value.
    [Fact]
    public void TheDeployWritesTheSettingNamesTheFunctionsRead()
        => Assert.Equal(
            new[] { maas.Functions.FunctionSettings.KustoQueryUriSetting, maas.Functions.FunctionSettings.KustoDatabaseSetting, maas.Functions.FunctionSettings.KeyVaultUriSetting,
                maas.Functions.FunctionSettings.AnthropicSecretNameSetting, maas.Functions.FunctionSettings.CallerRoleSetting, maas.Functions.FunctionSettings.DataExplorerClusterIdSetting,
                maas.Functions.FunctionSettings.BaselineModelSetting, maas.Functions.FunctionSettings.FoundryEmbeddingsUriSetting,
                maas.Functions.FunctionSettings.RestateModelSetting, maas.Functions.FunctionSettings.SummarizeModelSetting, maas.Functions.FunctionSettings.TestResourceGroupSetting,
                maas.Functions.FunctionSettings.DefaultDomainSetting, maas.Functions.FunctionSettings.EveUsersGroupIdSetting },
            new[] { FunctionAppSettingNames.KustoQueryUri, FunctionAppSettingNames.KustoDatabase, FunctionAppSettingNames.KeyVaultUri, FunctionAppSettingNames.AnthropicSecretName,
                FunctionAppSettingNames.CallerRole, FunctionAppSettingNames.DataExplorerClusterId, FunctionAppSettingNames.BaselineModel, FunctionAppSettingNames.FoundryEmbeddingsUri,
                FunctionAppSettingNames.RestateModel, FunctionAppSettingNames.SummarizeModel, FunctionAppSettingNames.TestResourceGroup,
                FunctionAppSettingNames.DefaultDomain, FunctionAppSettingNames.EveUsersGroupId });
    // ---- a grant is a grant whoever made it --------------------------------------------------------

    // The probe asks whether the role is held, not whether our own deterministically named assignment exists, so portal and CLI grants with random names count.
    // The payload is the ARM list shape.
    [Fact]
    public void ARoleGrantedUnderAnotherNameIsStillRead()
    {
        const string scope = "/subscriptions/s/resourceGroups/eve/providers/Microsoft.CognitiveServices/accounts/evefoundry";
        const string roleId = "a97b65f3-24c7-4388-baec-2e87135dc908";

        const string body = """
        {"value":[
          {"name":"79b40c25-033b-43e8-aecb-902c4337f646","properties":{
            "scope":"/subscriptions/s/resourceGroups/eve/providers/Microsoft.CognitiveServices/accounts/evefoundry",
            "roleDefinitionId":"/subscriptions/s/providers/Microsoft.Authorization/roleDefinitions/a97b65f3-24c7-4388-baec-2e87135dc908",
            "principalId":"11110003-0000-4000-8000-000000000003"}}
        ]}
        """;

        Assert.True(DeployArm.HoldsRole(body, scope, roleId));
    }

    // An assignment inherited from the resource group is not the grant declared at the resource, and reporting it as such would hide that the declaration was never applied.
    [Fact]
    public void AnInheritedAssignmentIsNotReadAsTheDeclaredGrant()
    {
        const string scope = "/subscriptions/s/resourceGroups/eve/providers/Microsoft.CognitiveServices/accounts/evefoundry";
        const string roleId = "a97b65f3-24c7-4388-baec-2e87135dc908";

        const string body = """
        {"value":[
          {"name":"1","properties":{
            "scope":"/subscriptions/s/resourceGroups/eve",
            "roleDefinitionId":"/subscriptions/s/providers/Microsoft.Authorization/roleDefinitions/a97b65f3-24c7-4388-baec-2e87135dc908"}}
        ]}
        """;

        Assert.False(DeployArm.HoldsRole(body, scope, roleId));
    }

    // Another role at the right scope is not this role.
    [Fact]
    public void AnotherRoleAtTheSameScopeIsNotReadAsThisOne()
    {
        const string scope = "/subscriptions/s/resourceGroups/eve/providers/Microsoft.CognitiveServices/accounts/evefoundry";

        const string body = """
        {"value":[
          {"name":"1","properties":{
            "scope":"/subscriptions/s/resourceGroups/eve/providers/Microsoft.CognitiveServices/accounts/evefoundry",
            "roleDefinitionId":"/subscriptions/s/providers/Microsoft.Authorization/roleDefinitions/00000000-0000-0000-0000-000000000000"}}
        ]}
        """;

        Assert.False(DeployArm.HoldsRole(body, scope, "a97b65f3-24c7-4388-baec-2e87135dc908"));
    }

    // A body we could not read says nothing about whether the role is held.
    [Theory]
    [InlineData("not json")] // not JSON at all
    [InlineData("{}")] // JSON with no value list
    [InlineData("{\"value\":\"nope\"}")] // a value that is not a list
    public void AnUnreadableAssignmentListIsNullRatherThanNo(string body)
    {
        Assert.Null(DeployArm.HoldsRole(body, "/scope", "role"));
    }

    // An empty list is a real answer: nobody holds anything here.
    [Fact]
    public void AnEmptyAssignmentListIsAnAnswerOfNo()
    {
        Assert.False(DeployArm.HoldsRole("{\"value\":[]}", "/scope", "role"));
    }

    // ---- Foundry is permanent ----------------------------------------------------------------------

    // evefoundry lives in the eve group with the project and model deployments, and the host is composed from the account name.
    [Fact]
    public void TheFoundryAccountNameCarriesNoTimestamp()
    {
        var context = DeployContexts.Create();

        Assert.Equal("evefoundry", context.FoundryAccountName);
        Assert.DoesNotContain(DeployContexts.Timestamp, context.FoundryAccountName);

        // Composed from the prefixes like every other permanent name, rather than hardcoded.
        var renamed = context with { PermanentPrefix = "atlas" };
        Assert.Equal("atlasfoundry", renamed.FoundryAccountName);
    }

    // The grants on the account follow it into the permanent group without being restated, because
    // the manifest resolves a "self" scope from the resource's own lifetime.
    [Fact]
    public void TheSignedInUsersFoundryGrantsMoveWithTheAccount()
    {
        var context = DeployContexts.Create();

        var grants = DeployAccess.GrantsFrom("role-assignment-you-foundry", context);

        Assert.NotEmpty(grants);
        Assert.All(grants, grant =>
        {
            Assert.Contains($"/resourceGroups/{context.PermanentResourceGroupName}/", grant.Scope, StringComparison.Ordinal);
            Assert.DoesNotContain(DeployContexts.Timestamp, grant.Scope);
            Assert.EndsWith($"/accounts/{context.FoundryAccountName}", grant.Scope, StringComparison.Ordinal);
        });
    }
    // The checked set is the adoption check: none of the three can be converged, so finding one wrong is a reason to stop rather than write.
    [Fact]
    public void TheFoundryAccountDeclaresWhatCannotBeChangedAfterwards()
    {
        var settings = DeployManifest.SettingsFor("microsoft-foundry", DeployContexts.Create());

        Assert.Equal(
            new[] { "kind", "properties.allowProjectManagement", "properties.customSubDomainName" },
            settings.Where(setting => setting.Kind == PermanentSettingKind.Immutable)
                .Select(setting => setting.Path)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray());

        // The subdomain is the account's own name, which is what makes it proof of ownership rather
        // than a value that could belong to anything.
        var subdomain = Assert.Single(settings, setting => setting.Path == "properties.customSubDomainName");
        Assert.Equal(DeployContexts.Create().FoundryAccountName, subdomain.Expected);
    }

    // disableLocalAuth is the one convergeable setting; publicNetworkAccess is a guard and never written, so the engine never overrides a policy or person.
    [Fact]
    public void TheFoundryAccountConvergesLocalAuthAndOnlyGuardsNetworkAccess()
    {
        var settings = DeployManifest.SettingsFor("microsoft-foundry", DeployContexts.Create());

        var localAuth = Assert.Single(settings, setting => setting.Path == "properties.disableLocalAuth");
        Assert.Equal(PermanentSettingKind.Key, localAuth.Kind);
        Assert.Equal("false", localAuth.AzureDefault);
        Assert.True(localAuth.IsConvergeable);

        var network = Assert.Single(settings, setting => setting.Path == "properties.publicNetworkAccess");
        Assert.Equal(PermanentSettingKind.Guard, network.Kind);
        Assert.False(network.IsConvergeable);

    }

    // ---- the call handler stack is permanent -------------------------------------------------------

    // Five resources, named for their TYPE, in the permanent group.
    [Fact]
    public void TheCallHandlerStackCarriesNoTimestamp()
    {
        var context = DeployContexts.Create();

        Assert.Equal("evefunc", context.CallHandlerName);
        Assert.Equal("eveasp", context.CallHandlerPlanName);
        Assert.Equal("evevnet", context.CallHandlerVnetName);
        Assert.Equal("evepep", context.CallHandlerPrivateEndpointName);

        foreach (string name in new[]
        {
            context.CallHandlerName,
            context.CallHandlerPlanName,
            context.CallHandlerVnetName,
            context.CallHandlerPrivateEndpointName
        })
        {
            Assert.DoesNotContain(DeployContexts.Timestamp, name);
        }

        var renamed = context with { PermanentPrefix = "atlas" };
        Assert.Equal("atlasfunc", renamed.CallHandlerName);
        Assert.Equal("atlasasp", renamed.CallHandlerPlanName);
    }

    // The storage account name is unique across Azure, so it is adopted, not composed: decision-the-storage-account-is-created-under-the-declared-name.
    [Fact]
    public void TheStorageAccountNameIsDeclaredRatherThanComposed()
    {
        var undeclared = DeployContexts.Create();

        Assert.Equal(string.Empty, undeclared.CallHandlerStorageName);

        // A prefix change does not invent one, which is what would happen if it were composed.
        Assert.Equal(string.Empty, (undeclared with { PermanentPrefix = "atlas" }).CallHandlerStorageName);

        var declared = undeclared with { DeclaredStorageAccountName = "evestorageblob" };
        Assert.Equal("evestorageblob", declared.CallHandlerStorageName);
    }
    // Each function app resource is permanent and declares settings, so its probe has something to check and no timestamped copy is ever made.
    [Theory]
    [InlineData("azure-call-handler")] // the function app
    [InlineData("azure-call-handler-plan")] // its hosting plan
    [InlineData("azure-call-handler-storage")] // its storage account
    [InlineData("azure-call-handler-network")] // its network
    [InlineData("azure-call-handler-private-endpoint")] // its private endpoint
    public void EveryCallHandlerResourceIsDeclaredPermanentWithSettings(string id)
    {
        var resource = DeployManifest.Resource(id, DeployContexts.Create());

        Assert.True(resource.IsPermanent, $"{id} is still declared timestamped.");
        Assert.DoesNotContain(DeployContexts.Timestamp, resource.Name);

        // A reconciled resource with no declared setting has nothing for the probe to check.
        Assert.NotEmpty(resource.Settings);
    }

    // Blob and Table are what Microsoft requires for identity-based host storage; Queue was granted for the Durable task hub, now removed, and stays until a deploy proves it unneeded.
    [Fact]
    public void TheStorageGrantsAreBlobTableAndQueueForTheTaskHub()
    {
        var grants = DeployManifest
            .Resource("azure-call-handler", DeployContexts.Create())
            .Grants
            .Select(grant => grant.Role)
            .ToArray();

        Assert.Equal(
            new[] { "Storage Blob Data Owner", "Storage Queue Data Contributor", "Storage Table Data Contributor" },
            grants.Where(role => role.StartsWith("Storage ", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray());
    }

    // Redundancy is recorded and never written, because a person may have chosen ZRS or GRS on purpose.
    [Fact]
    public void TheStorageSettingsReconcileWhatIsSafeAndRecordWhatIsNot()
    {
        var settings = DeployManifest.SettingsFor(
            "azure-call-handler-storage",
            DeployContexts.Create() with { DeclaredStorageAccountName = "evestorageblob" });

        var byPath = settings.ToDictionary(setting => setting.Path, StringComparer.Ordinal);

        // Convergeable: nothing is lost by closing the account to the internet, because the app
        // reaches it through the private endpoint.
        Assert.True(byPath["properties.publicNetworkAccess"].IsConvergeable);

        // NOT convergeable, each for its own reason.
        Assert.False(byPath["sku.name"].IsConvergeable);
        Assert.False(byPath["kind"].IsConvergeable);
        Assert.False(byPath["location"].IsConvergeable);

        // Guards are checked and never written, because this engine did not move them off a default.
        foreach (string guarded in new[]
        {
            "properties.allowBlobPublicAccess",
            "properties.supportsHttpsTrafficOnly",
            "properties.minimumTlsVersion"
        })
        {
            Assert.Equal(PermanentSettingKind.Guard, byPath[guarded].Kind);
            Assert.False(byPath[guarded].IsConvergeable);
        }
    }

    // The Test page's line reads dotnet test's own summary, so it says how many passed and failed rather than an exit code.
    [Theory]
    [InlineData("Test summary: total: 2255, failed: 0, succeeded: 2255, skipped: 0, duration: 16.1s", "2,255 of 2,255 passed")] // a clean run in a terminal
    [InlineData("Test summary: total: 2255, failed: 3, succeeded: 2252, skipped: 0, duration: 16.1s", "2,252 of 2,255 passed, 3 failed")] // failures named
    [InlineData("Test summary: total: 10, failed: 0, succeeded: 9, skipped: 1, duration: 1s", "9 of 10 passed, 1 skipped")] // a skipped case
    [InlineData("Passed!  - Failed:     0, Passed:  2259, Skipped:     0, Total:  2259, Duration: 19 s - eve-tests.dll (net8.0)", "2,259 of 2,259 passed")] // captured output, as the page reads it
    [InlineData("Failed!  - Failed:     2, Passed:  2257, Skipped:     0, Total:  2259, Duration: 19 s - eve-tests.dll (net8.0)", "2,257 of 2,259 passed, 2 failed")] // captured output with failures
    [InlineData("Test Run Successful.\nTotal tests: 2281\n     Passed: 2281\n Total time: 15.2 Seconds", "2,281 of 2,281 passed")] // the console logger at normal detail, as the page asks for it
    [InlineData("Test Run Failed.\nTotal tests: 10\n     Passed: 8\n     Failed: 1\n    Skipped: 1\n Total time: 1 Seconds", "8 of 10 passed, 1 failed, 1 skipped")] // normal detail with a failure and a skip
    public void TheTestPageReadsTheSummaryLine(string output, string line)
        => Assert.Equal(line, TestRunSummary.Read("build eve-tests\n" + output + "\nBuild succeeded")!.Line);

    // Every Run says in Logs what NuGet's advisories hold against the packages, and one dotnet could not answer is never read as clean.
    [Theory]
    [InlineData("The given project `eve-tests` has no vulnerable packages given the current sources.", true, "Packages: no known vulnerabilities in 1 project")] // clean
    [InlineData("Project `eve-interface` has the following vulnerable packages\n   [net8.0]:\n   Top-level Package      Requested   Resolved   Severity   Advisory URL\n   > System.Text.Json     8.0.0       8.0.0      High       https://github.com/advisories/GHSA-1", true, "Packages: 1 vulnerable: System.Text.Json 8.0.0 High")] // one hole, named
    [InlineData("error: Unable to load the service index for source https://api.nuget.org/v3/index.json.", false, "Packages: not checked, error: Unable to load the service index for source https://api.nuget.org/v3/index.json.")] // offline
    public void EveryRunSaysWhatThePackageAdvisoriesHold(string output, bool isChecked, string line)
    {
        var audit = PackageAudit.Read([output]);
        Assert.Equal(isChecked, audit.Checked);
        Assert.Equal(line, audit.Line);
    }

    // The projects whose packages are audited are the solution's own list, since a second list left the laptop's service unaudited.
    [Fact]
    public void EveryProjectTheSolutionBuildsIsAudited()
        => Assert.Equal(["eve-interface/eve-interface.csproj", "eve-service/eve-service.csproj"], maas.DeployFromGitHub.TestReport.Projects("""
            <Solution>
              <Configurations><Platform Name="x64" /></Configurations>
              <Project Path="eve-interface/eve-interface.csproj"><Platform Solution="*|x64" Project="x64" /></Project>
              <Project Path="eve-service/eve-service.csproj"><Build Solution="Debug|*" Project="false" /></Project>
              <Project Path="eve-documentation/eve-documentation.csproj"><Build Solution="*|*" Project="false" /></Project>
            </Solution>
            """));

    // A LICENSE's copyright line names its holder by law, so the owner's name passes there and nowhere else, not even elsewhere in the LICENSE.
    [Theory]
    [InlineData("LICENSE", "Copyright (c) 2026 Alex Doe", 0)]                 // the holder, where the law puts it
    [InlineData("LICENSE", "Alex Doe may use this", 1)]                       // the name on another line of the LICENSE
    [InlineData("README.md", "Copyright (c) 2026 Alex Doe", 1)]               // a copyright line anywhere else
    public void A_licenses_copyright_line_may_name_its_holder(string path, string line, int found)
        => Assert.Equal(found, GovernanceAudit.Scan(path, line, ["Alex Doe"]).Count);

    // Every Run reads the tracked files for what must never be in one, each category caught by the line that breaks it and nothing else.
    [Theory]
    [InlineData("tenant = 3a3a3a3a-1111-2222-3333-444455556666", "Privacy")] // a value the local settings file holds, audit-fixture
    [InlineData("mail alex.doe@hotmail.example.co", "Privacy")] // an address that is no placeholder, audit-fixture
    [InlineData("mail alex.doe@mycontoso.com", "Privacy")] // a real domain that only ends in a placeholder's letters, audit-fixture
    [InlineData("key = sk-ant-api03-AbCdEfGhIjKlMnOpQrStUvWx", "Secrets")] // a real-looking key, audit-fixture
    [InlineData("the owner, 2026-11-23, on the pager", "Attribution")] // who said it when, audit-fixture
    [InlineData("this is shitty", "Language")] // not fit to publish, audit-fixture
    public void EachGovernanceCategoryCatchesItsOwnBreak(string line, string category)
    {
        var findings = GovernanceAudit.Scan("file.cs", line, ["3a3a3a3a-1111-2222-3333-444455556666"]);
        Assert.Equal(category, Assert.Single(findings).Category);
    }

    // What a placeholder, a test's stand-in or plain code says is not a finding.
    [Theory]
    [InlineData("alex@contoso.com and noreply@anthropic.com")] // placeholder and service addresses
    [InlineData("alex@tests.invalid, sam@mail.test and kim@shop.example")] // the endings nobody can own
    [InlineData("const string FakeKey = \"sk-ant-api03-AbCdEfGhIjKlMnOpQrStUvWx\";")] // a stand-in that says it is one
    [InlineData("var tenant = \"00000000-0000-0000-0000-000000000000\";")] // a zero id
    [InlineData("public static string Enrich(string prompt) => prompt;")] // plain code
    public void APlaceholderOrStandInIsNoFinding(string line)
        => Assert.Empty(GovernanceAudit.Scan("file.cs", line, GovernanceAudit.PrivateValues(new System.Text.Json.Nodes.JsonObject { ["tenantId"] = "00000000-0000-0000-0000-000000000000" })));

    // Before a change goes live one finding fails it and every finding is named, past the ten a Logs row holds; nothing read is no pass either.
    [Fact]
    public void AFindingOrNothingReadFailsAChangeBeforeItGoesLive()
    {
        var clean = new GovernanceResult(GovernanceAudit.Secrets, 3, []);
        var found = new GovernanceResult(GovernanceAudit.Privacy, 3, Enumerable.Range(1, 11).Select(line => new GovernanceFinding(GovernanceAudit.Privacy, $"file.cs:{line}", "an address")).ToArray());

        Assert.Equal((true, "Secrets: clean in 3 files"), Said([clean]));
        var (passed, lines) = maas.DeployFromGitHub.CheckGovernance.Verdict([clean, found]);
        Assert.False(passed);
        Assert.Equal(13, lines.Count);
        Assert.Equal("Privacy: file.cs:11 an address", lines[^1]);
        Assert.False(Said([new(GovernanceAudit.Privacy, 0, [])]).Passed);

        static (bool Passed, string Lines) Said(IReadOnlyList<GovernanceResult> results)
        {
            var verdict = maas.DeployFromGitHub.CheckGovernance.Verdict(results);
            return (verdict.Passed, string.Join('\n', verdict.Lines));
        }
    }

    // A Silver chunk goes with any turn behind it, and a purge of everyone but some keeps only the Silver chunks wholly theirs.
    [Fact]
    public void ASilverChunkIsPurgedWithAnyTurnBehindIt()
    {
        Assert.Equal("array_length(set_intersect(TranscriptIds, dynamic([\"t1\"]))) > 0", maas.Purge.PurgeRecordedData.TurnPredicate(maas.Data.EveTables.SilverChunks, "\"t1\""));
        Assert.Equal("true", maas.Purge.PurgeRecordedData.OtherTurnsPredicate(maas.Data.EveTables.SilverChunks, []));
        Assert.Contains(maas.Data.EveTables.SilverChunks, maas.Purge.PurgeRecordedData.Transcripts.Tables);
    }

    // What a call cost goes with the turn it was for, or with any of the several it was for; one that was for no turn is no one's and stays.
    [Fact]
    public void ACostIsPurgedWithAnyTurnItWasFor()
    {
        Assert.Equal("TranscriptId in (\"t1\") or array_length(set_intersect(TranscriptIds, dynamic([\"t1\"]))) > 0", maas.Purge.PurgeRecordedData.TurnPredicate(maas.Data.EveTables.Costs, "\"t1\""));
        Assert.Equal("isnotempty(TranscriptId) or array_length(TranscriptIds) > 0", maas.Purge.PurgeRecordedData.OtherTurnsPredicate(maas.Data.EveTables.Costs, []));
        Assert.Equal("(isnotempty(TranscriptId) and TranscriptId !in (\"t1\")) or array_length(set_difference(TranscriptIds, dynamic([\"t1\"]))) > 0", maas.Purge.PurgeRecordedData.OtherTurnsPredicate(maas.Data.EveTables.Costs, ["t1"]));
    }

    // The audit's own examples say so, and a line that does is never a finding.
    [Fact]
    public void ALineMarkedAsTheAuditsOwnExampleIsNoFinding()
        => Assert.Empty(GovernanceAudit.Scan("file.cs", "the owner, 2026-11-23, said damn // " + GovernanceAudit.FixtureMark, [])); // audit-fixture

    // The private values are every id, address and name the local settings file holds, and a placeholder of zeros is none of them.
    [Fact]
    public void ThePrivateValuesAreWhatTheLocalSettingsFileHolds()
    {
        var local = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""
            {"tenantId":"00000000-0000-0000-0000-000000000000","subscriptionId":"abcd1234-0000-4000-8000-000000000001",
             "administrators":["alex@contoso.com"],"eveUsers":[{"email":"sam@contoso.com","displayName":"Sam Lee"}],"overrides":{"x":"not private"}}
            """)!;
        Assert.Equal(new[] { "abcd1234-0000-4000-8000-000000000001", "alex@contoso.com", "sam@contoso.com", "Sam Lee" }, GovernanceAudit.PrivateValues(local));
    }

    // A run whose output has no summary the reader knows is counted from its results file instead.
    [Fact]
    public void ARunsCountsComeFromItsCasesWhenItsOutputHasNoSummary()
        => Assert.Equal("1 of 3 passed, 1 failed, 1 skipped", TestRunSummary.Of(ReadTestResults.Read(Trx).Take(3).ToArray()).Line);

    // The Test page ends on a verdict: every test passing, or how many failed out of how many.
    [Theory]
    [InlineData(2368, 0, 2368, "All tests pass: 2,368 of 2,368")] // every test passed
    [InlineData(2368, 1, 2367, "1 test fails: 2,367 of 2,368 pass")] // one failure, said in the singular
    [InlineData(2368, 3, 2365, "3 tests fail: 2,365 of 2,368 pass")] // several failures
    public void TheTestPageEndsOnAVerdict(int total, int failed, int passed, string verdict)
        => Assert.Equal(verdict, new TestRunSummary(total, failed, passed, 0).Verdict);

    // The verdict's line starts with a capital, but a project's name keeps its own spelling.
    [Theory]
    [InlineData("eve-functions does not compile", "✗  eve-functions does not compile")] // a project's name, lower case as it is spelt
    public void TheVerdictKeepsAProjectsNameAsItIsSpelt(string line, string expected)
        => Assert.Equal(expected, TestRunSummary.Proclamation(expected.StartsWith("✓", StringComparison.Ordinal), line));

    // The footer says the verdict with a tick for a pass and a cross for anything else, including a run that never reported.
    [Theory]
    [InlineData(true, "All tests pass: 2,386 of 2,386", "✓  All tests pass: 2,386 of 2,386")] // every test passed
    [InlineData(false, "1 test fails: 2,385 of 2,386 pass", "✗  1 test fails: 2,385 of 2,386 pass")] // a failure
    [InlineData(false, "the tests stopped before they reported (exit code 1)", "✗  The tests stopped before they reported (exit code 1)")] // a run that never reported starts with a capital
    public void TheTestPageProclaimsItsVerdict(bool passed, string line, string proclamation)
        => Assert.Equal(proclamation, TestRunSummary.Proclamation(passed, line));

    // A failing test's row in Logs holds its name, how it ran and why it failed, so copying the row's detail holds what to fix.
    [Fact]
    public void A_failing_tests_row_holds_its_name_how_it_ran_and_why()
    {
        var failed = new TestCaseResult("maas.Tests.B.Fails", TestCaseOutcome.Failed, TimeSpan.FromMilliseconds(12), " Expected 1, got 2 ");

        string line = TestRunSummary.FailureLine(failed, null).Replace("\r\n", "\n");

        Assert.StartsWith("Test failed: maas.Tests.B.Fails\n", line);
        Assert.Contains("Ran: Failed · 12 ms", line);
        Assert.EndsWith("\nExpected 1, got 2", line);
    }

    // A run that stopped before the summary is not a pass, whatever its exit code said.
    [Fact]
    public void ATestRunWithNoSummaryLineReadsAsUnfinished()
        => Assert.Null(TestRunSummary.Read("error CS0246: The type or namespace name 'Rex' could not be found"));

    private const string Trx = """
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            <UnitTestResult testName="maas.Tests.B.Passes" outcome="Passed" duration="00:00:00.0123000" />
            <UnitTestResult testName="maas.Tests.A.Passes" outcome="Passed" duration="00:00:01.5000000" />
            <UnitTestResult testName="maas.Tests.C.IsSkipped" outcome="NotExecuted" duration="00:00:00" />
            <UnitTestResult testName="maas.Tests.D.Fails(dog: &quot;Rex&quot;)" outcome="Failed" duration="00:00:00.2000000">
              <Output><ErrorInfo><Message>Assert.Equal() Failure</Message><StackTrace>at maas.Tests.D.Fails</StackTrace></ErrorInfo></Output>
            </UnitTestResult>
          </Results>
        </TestRun>
        """;

    // Every case from the results file, what failed first, then skipped, then passed, each by name, with why it failed.
    [Fact]
    public void TheResultsFileListsEveryCaseFailuresFirst()
    {
        var cases = ReadTestResults.Read(Trx);

        Assert.Equal(new[] { "maas.Tests.D.Fails(dog: \"Rex\")", "maas.Tests.C.IsSkipped", "maas.Tests.A.Passes", "maas.Tests.B.Passes" }, cases.Select(c => c.Name));
        Assert.Equal(new[] { TestCaseOutcome.Failed, TestCaseOutcome.Skipped, TestCaseOutcome.Passed, TestCaseOutcome.Passed }, cases.Select(c => c.Outcome));
        Assert.Equal("Assert.Equal() Failure" + Environment.NewLine + "at maas.Tests.D.Fails", cases[0].Message);
        Assert.Equal(TimeSpan.FromSeconds(1.5), cases[2].Duration);
    }

    // A results file that is missing or cut off lists nothing rather than stopping the page.
    [Theory]
    [InlineData(null)] // no file written
    [InlineData("<TestRun><Results>")] // cut off mid-write
    public void AnUnreadableResultsFileListsNothing(string? trx)
        => Assert.Empty(ReadTestResults.Read(trx));

    // A case as dotnet's console logger prints it when it finishes, so the page can list it before the results file exists.
    [Theory]
    [InlineData("  Passed maas.Tests.A.Passes [3 ms]", "maas.Tests.A.Passes", TestCaseOutcome.Passed, 3)] // a pass in milliseconds
    [InlineData("  Failed maas.Tests.D.Fails(dog: \"Rex\") [1 s]", "maas.Tests.D.Fails(dog: \"Rex\")", TestCaseOutcome.Failed, 1000)] // a theory row's failure, in seconds
    [InlineData("  Skipped maas.Tests.C.IsSkipped [< 1 ms]", "maas.Tests.C.IsSkipped", TestCaseOutcome.Skipped, 0)] // a skip too quick to time
    [InlineData("  Passed maas.Tests.E.Takes(rows: [1, 2]) [2 m 3 s]", "maas.Tests.E.Takes(rows: [1, 2])", TestCaseOutcome.Passed, 123000)] // brackets in the arguments and minutes in the time
    public void AFinishedCaseIsReadFromItsConsoleLine(string line, string name, TestCaseOutcome outcome, int milliseconds)
    {
        var result = ReadTestResults.ReadConsoleLine(line);

        Assert.NotNull(result);
        Assert.Equal(name, result.Name);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), result.Duration);
    }

    // Every other line dotnet prints is not a case.
    [Theory]
    [InlineData("  Error Message:")] // the heading under a failure
    [InlineData("Passed!  - Failed:     0, Passed:  2259, Skipped:     0, Total:  2259, Duration: 19 s - eve-tests.dll (net8.0)")] // the summary
    [InlineData(null)] // the end of the stream
    public void ALineThatIsNotACaseReadsAsNothing(string? line)
        => Assert.Null(ReadTestResults.ReadConsoleLine(line));

    // A wait's time comes off its first line to stand by the spinner, the words staying on the left.
    [Theory]
    [InlineData("Testing 12 so far: elapsed 0:03\nTrialTests.AFinishedRun", "Testing 12 so far\nTrialTests.AFinishedRun", "0:03")] // the time on the first line, the latest test under it
    [InlineData("Checking the function app · 1:02:03", "Checking the function app", "1:02:03")] // over an hour
    [InlineData("Starting the function app…", "Starting the function app…", "")] // no time to take
    public void APopupsTimeStandsByItsSpinner(string text, string words, string time)
        => Assert.Equal((words, time), maas.Controls.StatusPopupLines.SplitTime(text));

    // Run tests the classes a change reaches: a changed source file reaches every test file naming its type, a changed test file reaches itself, and
    // anything it cannot follow runs the whole suite.
    [Theory]
    [InlineData("eve-interface/Data/ChunkFolding.cs", "ChunkTests")] // a source file reaches the test file that names its type
    [InlineData("eve-tests/LogTests.cs", "LogTests")] // a changed test file reaches itself
    [InlineData("eve-interface/Data/Nobody.cs", "")] // nothing names it, so nothing runs past the build
    [InlineData("eve-tests/eve-tests.csproj", null)] // a project file changed: everything
    public void Run_tests_the_classes_a_change_reaches(string changed, string? expected)
    {
        var was = new Dictionary<string, string>
        {
            ["eve-interface/Data/ChunkFolding.cs"] = "a", ["eve-interface/Data/Nobody.cs"] = "a", ["eve-tests/eve-tests.csproj"] = "a",
            ["eve-tests/ChunkTests.cs"] = "a", ["eve-tests/LogTests.cs"] = "a", ["eve-tests/DeployTests.cs"] = "a",
        };
        var now = was.ToDictionary(file => file.Key, file => file.Key == changed ? "b" : file.Value);
        var tests = new Dictionary<string, string>
        {
            ["eve-tests/ChunkTests.cs"] = "public class ChunkTests { void A() => ChunkFolding.Body.ToString(); }",
            ["eve-tests/LogTests.cs"] = "public class LogTests { }",
            ["eve-tests/DeployTests.cs"] = "public class DeployTests { }",
        };
        var at = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);

        var classes = TestLineage.ClassesToRun(new TestLineage.Record(at.AddHours(-1), was), now, tests, at);

        Assert.Equal(expected, classes is null ? null : string.Join(",", classes));
    }

    // The package audit is reused only for the same project files, under a day old, when it was actually checked; anything else asks NuGet.
    [Theory]
    [InlineData("p1", 2, true, "p1", true)] // same projects, two hours old, checked
    [InlineData("p1", 2, true, "p2", false)] // a project file changed
    [InlineData("p1", 25, true, "p1", false)] // a day old
    [InlineData("p1", 2, false, "p1", false)] // NuGet could not be asked last time
    public void The_package_audit_is_asked_again_only_when_it_could_have_changed(string was, int hoursAgo, bool checkedThen, string now, bool reused)
    {
        var at = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);
        var last = new TestLineage.PackageAuditRecord(was, at.AddHours(-hoursAgo), new PackageAudit(checkedThen, 3, [], checkedThen ? "" : "offline"));

        Assert.Equal(reused, TestLineage.PackageAuditStillGood(last, now, at) is not null);
    }

    // With nothing recorded, or a day past the last full run, the whole suite runs, since a test can break through a type it never names.
    [Theory]
    [InlineData(false, 1, true)] // nothing recorded yet
    [InlineData(true, 25, true)] // a day past the last full run
    [InlineData(true, 1, false)] // within the day, so the change decides
    public void The_whole_suite_runs_when_nothing_is_recorded_or_a_day_has_passed(bool recorded, int hoursSinceFull, bool everything)
    {
        var files = new Dictionary<string, string> { ["eve-tests/LogTests.cs"] = "a" };
        var at = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);
        var last = recorded ? new TestLineage.Record(at.AddHours(-hoursSinceFull), files) : null;

        Assert.Equal(everything, TestLineage.ClassesToRun(last, files, new Dictionary<string, string> { ["eve-tests/LogTests.cs"] = "public class LogTests { }" }, at) is null);
    }

    // The table shows the class without its namespace and the test with its theory row, split at the last dot before the arguments.
    [Theory]
    [InlineData("maas.Tests.RunStepTests.ACapStopsTheRun(cap: \"cost\")", "RunStepTests", "ACapStopsTheRun(cap: \"cost\")")] // a theory row
    [InlineData("maas.Tests.A.B(name: \"x.y\")", "A", "B(name: \"x.y\")")] // a dot inside the arguments
    [InlineData("Lonely", "", "Lonely")] // no class at all
    public void ATestNameSplitsIntoClassAndTest(string name, string className, string testName)
        => Assert.Equal((className, testName), new TestCaseResult(name, TestCaseOutcome.Passed, TimeSpan.Zero, string.Empty).Parts);

    // Each test's description is the comment above it, under its class and method; a test with no comment has none, and a comment mentioning "class" does not move the owner.
    [Fact]
    public void ATestsDescriptionIsTheCommentAboveIt()
    {
        const string source = """
            namespace maas.Tests;

            // One named equivalence class per row, stated beside it.
            public sealed class AlphaTests
            {
                // A cap stops the run
                // when it is reached.
                [Theory]
                [InlineData("cost")] // a cost cap
                public void ACapStopsTheRun(string cap) { }

                [Fact]
                public async Task NoCommentHere() { }

                private sealed class NestedHelper { }

                // A test below a nested helper class still belongs to its own class.
                [Fact]
                public void AfterTheHelper() { }
            }
            """;

        var descriptions = ReadTestDescriptions.FromSource(source);

        Assert.Equal("A cap stops the run when it is reached.", descriptions["AlphaTests.ACapStopsTheRun"]);
        Assert.False(descriptions.ContainsKey("AlphaTests.NoCommentHere"));
        Assert.Equal("A test below a nested helper class still belongs to its own class.", descriptions["AlphaTests.AfterTheHelper"]);
        Assert.Equal(2, descriptions.Count);
    }

    // Details says why a test exists, which case a theory row covers, and where it is written, read from the test's own source.
    [Fact]
    public void Details_say_why_the_case_and_where()
    {
        const string source = """
            public sealed class BetaTests
            {
                // A cap stops the run when it is reached.
                [Theory]
                [InlineData("cost")] // the money cap
                [InlineData("time")] // the clock cap
                public void ACapStopsTheRun(string cap) { }

                [Fact]
                public void NoCommentHere() { }
            }
            """;

        var metadata = ReadTestDescriptions.MetadataFromSource(source, "BetaTests.cs");
        var row = new TestCaseResult("maas.Tests.BetaTests.ACapStopsTheRun(cap: \"time\")", TestCaseOutcome.Passed, TimeSpan.Zero, string.Empty);
        var fact = new TestCaseResult("maas.Tests.BetaTests.NoCommentHere", TestCaseOutcome.Failed, TimeSpan.Zero, string.Empty);

        Assert.Equal(
            "Why: A cap stops the run when it is reached.\nCase: the clock cap\nWhere: BetaTests.cs, line 7, a theory of 2 rows\nRan: Passed · 0 ms",
            TestDetail.Facts(row, metadata["BetaTests.ACapStopsTheRun"], "0 ms").Replace("\r\n", "\n"));
        Assert.StartsWith("Why: not written yet", TestDetail.Facts(fact, metadata["BetaTests.NoCommentHere"], "0 ms"));
    }

    // A case is looked up by its class and method, without the namespace or a theory row's arguments.
    [Theory]
    [InlineData("maas.Tests.AlphaTests.ACapStopsTheRun(cap: \"cost\")", "AlphaTests.ACapStopsTheRun")] // a theory row
    [InlineData("maas.Tests.AlphaTests.NoCommentHere", "AlphaTests.NoCommentHere")] // a fact
    public void ACaseIsLookedUpByClassAndMethod(string name, string key)
        => Assert.Equal(key, ReadTestDescriptions.KeyOf(new TestCaseResult(name, TestCaseOutcome.Passed, TimeSpan.Zero, string.Empty)));

    // The window opens at its small size centred on the primary screen, a second one connected or not, and never larger than the screen.
    [Theory]
    [InlineData(false, 1920, 1200, 600, 300, 720, 600, "one screen: centred on it")]
    [InlineData(true, 1920, 1200, 600, 300, 720, 600, "a second screen, to the left: still the primary")]
    [InlineData(false, 640, 480, 0, 0, 640, 480, "a small screen: no larger than its work area")]
    public void TheWindowOpensSmallerOnThePrimaryScreen(bool second, int width, int height, int x, int y, int w, int h, string equivalenceClass)
    {
        var primary = new WindowScreen(new WindowBounds(0, 0, width, height), IsPrimary: true);
        var screens = second ? new[] { primary, new WindowScreen(new WindowBounds(-1920, 0, 1920, 1200), IsPrimary: false) } : new[] { primary };

        Assert.True(new WindowBounds(x, y, w, h) == PlaceWindow.On(screens), equivalenceClass);
    }

    // Storage on Lexicons and Benchmarks opens the account's containers in the portal in eve's own tenant, and shows only once a deploy has
    // named all four parts.
    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000009", "00000000-0000-0000-0000-000000000001", "maasrg", "maasstorage", "https://portal.azure.com/#@00000000-0000-0000-0000-000000000009/resource/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/maasrg/providers/Microsoft.Storage/storageAccounts/maasstorage/containersList")] // all four named, in eve's tenant
    [InlineData("00000000-0000-0000-0000-000000000009", "00000000-0000-0000-0000-000000000001", "maasrg", null, null)] // no account named yet
    [InlineData("00000000-0000-0000-0000-000000000009", "", "maasrg", "maasstorage", null)] // no subscription chosen yet
    [InlineData(null, "00000000-0000-0000-0000-000000000001", "maasrg", "maasstorage", null)] // no tenant, which would open in whatever tenant the browser is signed in to
    public void StorageOpensTheAccountsContainersInThePortal(string? tenant, string? subscription, string? group, string? account, string? address)
        => Assert.Equal(address, maas.Data.AzurePortalLinks.StorageContainers(tenant, subscription, group, account)?.AbsoluteUri);
}
