using maas.Data;
using maas.Deploy;
using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace maas.Tests;

// Exercises runtime interpretation of permanent-resource settings and their deployment metadata.
public sealed class DeployManifestTests
{
    private static DeployContext Context() => DeployContexts.Create();

    // Every declared resource says which turns carry its Azure cost, in a spelling the Costs tab and the chat's Cost line read.
    [Fact]
    public void EveryResourceDeclaresACostTieOff()
    {
        var undeclared = DeployManifest.Resources(Context())
            .Where(resource => CostTieOffs.Parse(resource.CostTieOff) is null)
            .Select(resource => $"{resource.Id} ({(resource.CostTieOff.Length == 0 ? "none" : resource.CostTieOff)})")
            .ToArray();

        Assert.Empty(undeclared);
    }

    // A resource provider missing from the set fails a fresh subscription's deploy with an error that never names it.
    // Graph is not ARM, and every subscription has Microsoft.Resources and Microsoft.Authorization registered.
    [Fact]
    public void EveryNamespaceTheManifestCreatesInIsAResourceProviderTheDeployLists()
    {
        var unlisted = DeployManifest.Resources(Context())
            .Select(resource => resource.Type.Split('/')[0])
            .Where(providerNamespace => providerNamespace is not ("Microsoft.Graph" or "Microsoft.Resources" or "Microsoft.Authorization"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(providerNamespace => !DeployResourceProvider.All.Contains(providerNamespace, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        Assert.Empty(unlisted);
    }

    // Everything the deploy makes in the group is declared by name, so the Foundry project and the storage DNS zone resolve to real ARM ids.
    [Theory]
    [InlineData("microsoft-foundry-project", "/providers/Microsoft.CognitiveServices/accounts/projects/")] // a child of the Foundry account, named account/project
    [InlineData("azure-call-handler-private-dns-zone", "/providers/Microsoft.Network/privateDnsZones/privatelink.blob.core.windows.net")] // a fixed name Azure requires for blob private links
    public void WhatTheDeployCreatesBesideItsRowsIsDeclared(string id, string expectedFragment)
    {
        string armId = DeployManifest.ArmIdFor(id, Context());

        Assert.Contains(expectedFragment, armId, StringComparison.Ordinal);
        Assert.DoesNotContain("{", armId, StringComparison.Ordinal);
    }

    // The GitHub identity holds its deploy's roles on that deploy's group and nowhere above it, so no grant to it reaches the subscription.
    [Fact]
    public void TheGitHubDeployIdentityHoldsItsRolesOnItsOwnGroupAlone()
    {
        var context = Context() with { PermanentPrefix = "maas", GitHubDeployPrefix = "eve" };
        var grants = DeployAccess.Declared("role-assignment-github-deploy-resource-group", context);

        Assert.Equal(new[] { "Contributor", "Role Based Access Control Administrator" }, grants.Select(grant => grant.Role).Order(StringComparer.Ordinal).ToArray());
        Assert.All(grants, grant => Assert.Equal($"/subscriptions/{DeployContexts.SubscriptionId}/resourceGroups/eve", grant.Scope));
        Assert.DoesNotContain(DeployManifest.Resources(context).SelectMany(resource => resource.Grants),
            grant => grant.Principal == "github-deploy-identity" && grant.Scope.TrimEnd('/') == $"/subscriptions/{DeployContexts.SubscriptionId}");
    }

    // The desktop and eve-deploy build their rows from the one catalog, so every manifest row has a step that answers to its id.
    [Fact]
    public void TheCatalogBuildsAStepForEveryManifestRow()
    {
        var catalog = DeployStepCatalog.Build(new DeployStepServices(_ => null!, () => null, () => Context() with { TestCopies = ["test02"] }, () => []));

        Assert.Equal(DeployManifest.StepsWithCopies(["test02"]).Select(row => row.Step.Id), catalog.Select(entry => entry.Declared.Id));
        Assert.All(catalog.Where(entry => entry.Declared.Generate is null), entry => Assert.Equal(entry.Declared.Id, Assert.Single(entry.Steps).Id));
    }

    // A headless run holds no directory permission, so a row that writes the directory, a secret's value or this computer is left to a person.
    [Fact]
    public void EveryRowThatWritesTheDirectoryIsLeftToAPerson()
    {
        var context = Context();
        var directoryRows = DeployManifest.Steps()
            .Where(step => step.RoleAssignment is not null && DeployAccess.Declared(step.Id, context).Any(grant => grant.Mechanism == GrantMechanisms.AppRole))
            .Select(step => step.Id)
            .Concat(["azure-application-registration", DeployEveUsers.StepId, DeployDesktopPackage.StepId]);

        Assert.All(directoryRows, id => Assert.True(DeployManifest.Step(id).NeedsPerson, $"{id} writes what only a person may write"));
    }

    // ---- the model catalog -------------------------------------------------------------------------

    // Only the latest of each family stays, beside the one its judge is held to: any other would be priced and never run.
    [Fact]
    public void TheCatalogHoldsEachFamilysLatestAndItsJudgeAndMarksADefaultFamily()
    {
        var catalog = DeployManifest.Catalog();

        Assert.Equal(catalog.Families.Select(family => catalog.Newest(family).Model).Concat(catalog.JudgeModels.Values).Distinct().Order(), catalog.Models.Select(model => model.Model).Order());
        Assert.Contains(catalog.DefaultFamily, catalog.Families);
    }

    // A newer model of a family answers from the day it is in the catalog, while the benchmark's judge stays where its old scores were made.
    [Theory]
    [InlineData("Sonnet", "claude-sonnet-5-6", "claude-sonnet-5-5", "a family whose judge is held")]
    [InlineData("claude-opus-5-5", "claude-opus-5-6", "claude-opus-5-5", "an exact id, read as its family")]
    [InlineData("Haiku", "claude-haiku-5-5", "claude-haiku-5-5", "a family with no judge held judges on its newest")]
    [InlineData(null, "claude-sonnet-5-6", "claude-sonnet-5-5", "no seat stored is the default family's")]
    public void TheNewestModelAnswersAndTheJudgeStaysWhereItIsHeld(string? seat, string answers, string judges, string equivalenceClass)
    {
        var catalog = DeployManifest.Catalog();

        Assert.True((answers, judges) == (catalog.ModelFor(seat), catalog.JudgeModelFor(seat)), $"{equivalenceClass}: {catalog.ModelFor(seat)}, {catalog.JudgeModelFor(seat)}");
    }

    // A judge held to a model nothing prices stops the deploy rather than judging at no recorded cost.
    [Fact]
    public void AJudgeHeldToAModelTheCatalogLacksIsRefused()
        => Assert.Throws<InvalidOperationException>(() => new ModelCatalog(DeployManifest.CatalogModels(), "Sonnet", judgeModels: new Dictionary<string, string> { ["Sonnet"] = "claude-sonnet-0" }));

    // Each model is in the catalog once with a real reason, so Configure never offers a duplicate or an unexplained model.
    [Fact]
    public void TheCatalogNamesEachModelOnceWithAReason()
    {
        var catalog = DeployManifest.CatalogModels();

        Assert.Equal(catalog.Count, catalog.Select(model => model.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(catalog, model => Assert.True(model.Reason.Length > model.Model.Length, $"{model.Model} has no real reason."));
    }

    // The row is declared under Azure Data Explorer and waits for the table it appends to.
    [Fact]
    public void ModelRatesIsADeclaredRowThatRequiresTheRatesTable()
    {
        var step = DeployManifest.Step(DeployModelRates.StepId);

        Assert.Equal(("Model Rates", "azure-data-explorer"), (step.Title, step.Parent));
        Assert.Equal(new[] { EveTables.Rates }, step.AlsoRequires);
        Assert.Equal(DeployModelRates.StepId, new DeployModelRates(_ => null!).Id);
    }

    // ---- the schema rules that make the kinds mean something --------------------------------------

    // A key setting is a deliberate move off an Azure default, so it must name the default it left; a SKU with no default is required, not key.
    [Fact]
    public void AKeySettingNamesTheAzureDefaultItWasMovedOffAnd()
    {
        var context = Context();
        int seen = 0;

        foreach (var resource in DeployManifest.Resources(context))
        {
            foreach (var setting in resource.Settings.Where(s => s.Kind == PermanentSettingKind.Key))
            {
                seen++;

                Assert.True(
                    setting.AzureDefault is not null,
                    $"{resource.Id}/{setting.Path} is declared key but names no Azure default. A setting Azure has no default for is 'required', not 'key'.");
            }
        }

        // Counted, because the inner loop is filtered: with no key settings left in the manifest
        // this would run zero assertions and pass, reporting a rule nothing was measured against.
        Assert.True(seen > 0, "No key settings are declared anywhere, so this rule checked nothing.");
    }

    // The mirror: required means Azure has no default, so declaring one is a contradiction.
    [Fact]
    public void ARequiredSettingDeclaresNoAzureDefault()
    {
        var context = Context();
        int seen = 0;

        foreach (var resource in DeployManifest.Resources(context))
        {
            foreach (var setting in resource.Settings.Where(s => s.Kind == PermanentSettingKind.Required))
            {
                seen++;

                Assert.True(
                    setting.AzureDefault is null,
                    $"{resource.Id}/{setting.Path} is declared required but names an Azure default. If Azure has a default, the setting is 'key'.");
            }
        }

        Assert.True(seen > 0, "No required settings are declared anywhere, so this rule checked nothing.");
    }

    // A guard is a setting AT its default that something depends on staying there. If the expected
    // value and the default disagree, it is not a guard.
    [Fact]
    public void AGuardExpectsExactlyTheAzureDefault()
    {
        var context = Context();
        int seen = 0;

        foreach (var resource in DeployManifest.Resources(context))
        {
            foreach (var setting in resource.Settings.Where(s => s.Kind == PermanentSettingKind.Guard))
            {
                seen++;

                Assert.Equal(setting.AzureDefault, setting.Expected);
            }
        }

        Assert.True(seen > 0, "No guard settings are declared anywhere, so this rule checked nothing.");
    }

    // Reason is not decoration. A checked set whose entries cannot say why they are checked decays
    // into a list nobody dares change.
    [Fact]
    public void EverySettingAndGrantCarriesARealReason()
    {
        var context = Context();
        int settingsSeen = 0;
        int grantsSeen = 0;

        foreach (var resource in DeployManifest.Resources(context))
        {
            foreach (var setting in resource.Settings)
            {
                settingsSeen++;

                Assert.True(
                    setting.Reason.Length > setting.Path.Length,
                    $"{resource.Id}/{setting.Path} has a reason no longer than its own name: {setting.Reason}");
            }

            foreach (var grant in resource.Grants)
            {
                grantsSeen++;

                Assert.True(
                    grant.Reason.Length > grant.Role.Length,
                    $"{resource.Id} grant of {grant.Role} has a reason no longer than the role name.");
            }
        }

        // Counted, because both loops are nested inside another: resources can be non-empty while
        // every one of them declares nothing, and this rule would then pass having measured nothing.
        Assert.True(settingsSeen > 0, "No resource declares a setting, so the reason rule checked nothing.");
        Assert.True(grantsSeen > 0, "No resource declares a grant, so the reason rule checked nothing.");
    }
}

// Every identity that reads and appends needs both database roles, because viewers and ingestors are not supersets of each other.
// The function app also holds database admin, because a Purge step's clear of NodeFirstAndLastSeen writes a hidden table nothing narrower reaches.
public sealed class DataExplorerGrantTests
{
    // Each identity holds exactly the database roles listed, so a role added or dropped is seen here before it reaches Azure.
    [Theory]
    [InlineData("role-assignment-call-handler-data-explorer", "viewers ingestors admins")] // Enrich and Transcribe read, fnGenerate appends, a Purge step clears NodeFirstAndLastSeen
    [InlineData("role-assignment-data-factory-data-explorer", "viewers ingestors admins")] // the pipelines' commands run as the factory, and the fold replaces SilverChunks, which only admin may
    public void EachManagedIdentityHoldsItsDatabaseRoles(string rowId, string expected)
    {
        var roles = KustoGrants(rowId).Where(grant => grant.Scope == "self").Select(grant => grant.Role).ToArray();

        Assert.Equal(expected.Split(' '), roles);
    }

    // Prepare reads and starts the cluster as the function app, so the one ARM grant on that row is on the cluster itself, beside its database roles.
    [Fact]
    public void TheFunctionAppsArmGrantIsOnTheClusterItself()
    {
        var context = DeployContexts.Create();
        var grant = Assert.Single(DeployAccess.GrantsFrom("role-assignment-call-handler-data-explorer", context));

        Assert.Equal(("Contributor", DeployManifest.ArmIdFor(DeployAzureDataExplorer.StepId, context)), (grant.Role, grant.Scope));
    }

    // The test copy runs a branch's code before anyone approves it, so its app holds nothing on the whole of a parent it shares with prod:
    // its own hubs by the names it writes, and only a read of the cluster. Prod, which shares nothing, holds each parent whole as before.
    [Fact]
    public void ASharingInstancesAppIsGrantedOnlyItsOwnPartOfWhatItShares()
    {
        var prod = DeployContexts.Create() with { PermanentPrefix = "eve", DeclaredResourceGroupName = "everg", GitHubDeployPrefix = "eve", GitHubDeployDeclaredResourceGroupName = "everg", TestDeployDeclaredResourceGroupName = "evetestrg" };
        var test = prod.AsTestDeploy().ForGitHubDeploy();
        string hubs = $"{DeployAzureEventHub.NamespaceResourceId(prod)}/eventhubs/";
        string[] own = [DeployAzureEventHub.RecordsHub(test), DeployAzureEventHub.LexiconJobsHub(test), DeployAzureEventHub.BenchmarkJobsHub(test)];

        var onHubs = DeployAccess.GrantsFrom("role-assignment-call-handler-event-hub", test);
        Assert.Equal(own.SelectMany(hub => new[] { ("Azure Event Hubs Data Receiver", hubs + hub), ("Azure Event Hubs Data Sender", hubs + hub) }).Order(),
            onHubs.Select(grant => (grant.Role, grant.Scope)).Order());
        Assert.All(onHubs, grant => Assert.Equal((grant.Role, DeployAzureEventHub.NamespaceResourceId(prod)), (grant.InPlaceOf!.Role, grant.InPlaceOf.Scope)));

        var onCluster = Assert.Single(DeployAccess.GrantsFrom("role-assignment-call-handler-data-explorer", test));
        Assert.Equal(("Reader", DeployAzureDataExplorer.ClusterResourceId(prod), "Contributor"), (onCluster.Role, onCluster.Scope, onCluster.InPlaceOf!.Role));

        Assert.All(DeployAccess.GrantsFrom("role-assignment-call-handler-event-hub", prod), grant => Assert.Equal((DeployAzureEventHub.NamespaceResourceId(prod), null), (grant.Scope, grant.InPlaceOf)));
    }

    // Whoever may write one policy on the shared gateway acts as that gateway, so a branch's try leaves its copy's front door alone, not even signing
    // in for it. Every row beneath the gateway that a workflow runs is asked, so a new one fails here until it asks WritesFrontDoor too; its id then
    // also joins EVE_DEPLOY_ONLY in deploy-eve.yml, or no copy ever gets it. decision-main-writes-every-copys-front-door
    [Theory]
    [InlineData(true, false, false)]   // a branch trying itself on a copy
    [InlineData(true, true, true)]     // main writing a copy's front door
    [InlineData(false, false, true)]   // the live eve writing its own
    public async Task OnlyMainWritesAFrontDoorOnTheSharedGateway(bool copy, bool asMain, bool signsIn)
    {
        bool signedIn = false;
        var context = (copy ? DeployContexts.TestCopy() : DeployContexts.Prod()) with { MainWritesFrontDoor = asMain };
        var catalog = DeployStepCatalog.Build(new DeployStepServices(_ => { signedIn = true; throw new InvalidOperationException("signed in"); }, () => null, () => context, () => []));
        var frontDoor = catalog.Where(entry => entry.Declared is { Parent: "azure-api-management", NeedsPerson: false }).SelectMany(entry => entry.Steps).ToList();

        Assert.NotEmpty(frontDoor);
        foreach (var step in frontDoor)
        {
            signedIn = false;
            var result = await step.RunAsync(context, new CapturingLog(), CancellationToken.None);
            Assert.True((signsIn, !signsIn, !signsIn) == (signedIn, result.Succeeded, result.WasSkipped), step.Id);
        }
    }

    // A page or tool a branch changed is first on a copy once merged, so main uses the copy's front door before it writes the live eve's, and each way
    // it can be broken stops the deploy there; what the gateway is only slow to serve is asked for again.
    [Theory]
    [InlineData("", 1, "", "everything as this build writes it")]
    [InlineData("tool", 9, "evetest-mcp has no find_photos tool", "a tool this build offers and the copy lacks")]
    [InlineData("sign-in", 9, "answered 200 to a chat with no sign-in, not 401", "a door that lets anybody in")]
    [InlineData("discovery", 9, "the sign-in discovery does not name where to sign in", "a chat not told where to sign in")]
    [InlineData("page", 9, "the web page is not this build's", "another build's page, whole in itself")]
    [InlineData("script", 9, "is not the content the page was published with", "a script that is not the page's own")]
    [InlineData("silent", 9, "the web page did not answer", "a gateway that does not answer")]
    [InlineData("page", 1, "", "a page the gateway was a moment late to serve")]
    public async Task ACopysFrontDoorIsUsedBeforeTheLiveOneIsWritten(string broken, int looks, string says, string equivalenceClass)
    {
        var context = DeployContexts.TestCopy();
        string home = WebInterface.Url(context);
        var files = WebInterface.ServedFiles(context, "1.2026.1225.1");
        int look = 0;
        bool Broken(string part) => broken == part && look <= looks;
        Task<string> Read(string url)
            => Broken("silent") && url == home ? Task.FromException<string>(new System.Net.Http.HttpRequestException("no answer"))
                : Task.FromResult(url == home ? (Broken("page") ? WebInterface.ServedFiles(context, "1.2026.1224.1") : files)[^1].Body
                    : url == DeployApiManagementMcpServer.ProtectedResourceUrl(context) ? (Broken("discovery") ? "{}" : EveOAuth.Issuer(context))
                    : Broken("script") ? "another build's" : files.Single(file => file.Address.Length > 0 && url.StartsWith(home + file.Address, StringComparison.Ordinal)).Body);

        var problems = await maas.DeployFromGitHub.CheckFrontDoor.ProblemsAsync(context, files[^1].Body,
            [() => { look++; return Task.FromResult(Broken("tool") ? DeployStepPresence.Differs("evetest-mcp has no find_photos tool") : DeployStepPresence.Exists("there")); }],
            _ => Task.FromResult(Broken("sign-in") ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.Unauthorized),
            Read, TimeSpan.Zero, tries: 3);

        string verdict = maas.DeployFromGitHub.CheckFrontDoor.Verdict(context, problems);
        Assert.True(says.Length == 0 ? problems.Count == 0 : verdict.Contains(says, StringComparison.Ordinal) && verdict.Contains("the live eve keeps hers", StringComparison.Ordinal), $"{equivalenceClass}: {verdict}");
    }

    // A further test copy is one more name in testCopies: its app, vault and database are its own, and it uses the first copy's storage account and
    // network by containers that carry its name, so no two copies ever read each other's code. decision-test-copies-share-one-storage-account
    [Fact]
    public void AFurtherTestCopyIsItsOwnButForTheFirstCopysStorage()
    {
        var prod = DeployContexts.Prod() with { GitHubDeployPrefix = "eve", TestCopies = ["test02"] };
        var first = prod.AsTestDeploy().ForGitHubDeploy();
        var second = prod.AsTestCopy("test02")!.ForGitHubDeploy();

        Assert.Equal(("evetest02", "evetest02rg", "eveapim", "evetestst"), (second.PermanentPrefix, second.PermanentResourceGroupName, DeployAzureApiManagement.ServiceName(second), second.CallHandlerStorageName));
        Assert.NotEqual(first.KeyVaultName, second.KeyVaultName);
        Assert.Equal(DeployManifest.ArmIdFor("azure-call-handler-storage", first), DeployManifest.ArmIdFor("azure-call-handler-storage", second));
        Assert.Equal(DeployManifest.ArmIdFor("azure-call-handler-network", first), DeployManifest.ArmIdFor("azure-call-handler-network", second));
        Assert.NotEqual(DeployManifest.ArmIdFor("azure-call-handler", first), DeployManifest.ArmIdFor("azure-call-handler", second));
        Assert.Equal(("app-package", "evetest02-app-package"), (first.ContainerName("app-package"), second.ContainerName("app-package")));
        Assert.All(DeployAccess.GrantsFrom("role-assignment-call-handler-storage", second), grant => Assert.Equal(DeployManifest.ArmIdFor("azure-call-handler-storage", first), grant.Scope));
        Assert.Null(prod.AsTestCopy("test03"));
    }

    // The limit on the shared cluster names every copy's database and never the live eve's, the same list from her deploy and from a copy's try,
    // or a copy would prove a rule that is not the one written. decision-test-copies-use-a-limited-share-of-data-explorer
    [Fact]
    public void TheLimitOnTheSharedClusterHoldsEveryCopyAndNeverTheLiveOne()
    {
        var prod = DeployContexts.Prod() with { GitHubDeployPrefix = "eve", TestCopies = ["test02"] };
        var copy = prod.AsTestCopy("test02")!.ForGitHubDeploy();

        Assert.Equal(["evetestdedb", "evetest02dedb"], DeployTestCopyLimits.Databases(prod.ForGitHubDeploy()));
        Assert.Equal(DeployTestCopyLimits.Databases(prod.ForGitHubDeploy()), DeployTestCopyLimits.Databases(copy));
        Assert.DoesNotContain(DeployAzureDataExplorer.DatabaseName(prod), DeployTestCopyLimits.Databases(prod));
    }

    // What the cluster gives back is judged limit by limit, since it prints both in JSON of its own; a copy added later is not sorted until written.
    [Theory]
    [InlineData(true, "evetestdedb,evetest02dedb", DeployStepPresenceState.Exists, "the limits and both copies")]
    [InlineData(true, "evetestdedb", DeployStepPresenceState.Differs, "a copy the rule does not name, though its name begins like the first's")]
    [InlineData(false, "evetestdedb,evetest02dedb", DeployStepPresenceState.Differs, "a group whose limits are not these")]
    [InlineData(null, "", DeployStepPresenceState.Missing, "no group")]
    public void TheLimitIsReadBackFromTheCluster(bool? limitsHold, string sorted, DeployStepPresenceState expected, string equivalenceClass)
    {
        string? group = limitsHold is null ? null : limitsHold.Value ? DeployTestCopyLimits.WorkloadGroupCommand : $"['{DeployTestCopyLimits.WorkloadGroup}'] {{}}";
        string policy = System.Text.Json.JsonSerializer.Serialize(DeployTestCopyLimits.ClassificationCommand(sorted.Split(',')));

        Assert.True(expected == DeployTestCopyLimits.Judge(group, policy, ["evetestdedb", "evetest02dedb"]).State, equivalenceClass);
    }

    // A further copy gets the rows only the laptop can run, each beside its first's and edged to its own, and never one that is the first copy's alone,
    // such as a permission given for one try.
    [Fact]
    public void AFurtherTestCopyGetsItsOwnPersonRowsAndNoneOfTheFirstCopysAlone()
    {
        var declared = DeployManifest.Steps();
        var added = DeployManifest.StepsWithCopies(["test02"]).Where(row => row.Copy == "test02").Select(row => row.Step).ToArray();
        var vault = added.Single(step => step.Id == "test02-deploy-role-assignment-you-key-vault");

        Assert.Equal(declared.Count(step => step.EachCopy), added.Length);
        Assert.All(added, step => Assert.True(step.NeedsPerson && step.Instance == DeployManifestStep.TestDeployInstance, step.Id));
        Assert.Equal(("test02-deploy-resource-group", "Test02 Deploy Key Vault"), (vault.Parent, Assert.Single(vault.AlsoRequires)));
        Assert.Equal("role-assignment-test02-deploy-resource-group", added.Single(step => step.Title == "Role Assignment Test02 Deploy Resource Group").Id);
        Assert.Contains("Anthropic Key", added.Single(step => step.Id == "test02-deploy-anthropic-keys").AlsoRequires);
        var ids = declared.Concat(added).Select(step => step.Id).ToHashSet();
        var titles = declared.Concat(added).Select(step => step.Title).ToHashSet();
        Assert.All(added, step => Assert.True(ids.Contains(step.Parent!) && step.AlsoRequires.All(titles.Contains), $"{step.Id} waits on a row nobody declares"));
        Assert.DoesNotContain(added, step => step.Id.Contains("add-user-permission", StringComparison.Ordinal));
        Assert.Equal(declared.Select(step => step.Id), DeployManifest.StepsWithCopies([]).Select(row => row.Step.Id));
    }

    // Each of a copy's rows works on that copy alone, and one named for a copy nobody declares works on nothing.
    [Fact]
    public async Task ACopysRowWorksOnItsOwnGroupAndNotTheFirsts()
    {
        var context = DeployContexts.Prod() with { GitHubDeployPrefix = "eve", TestCopies = ["test02"] };
        var seen = new List<string>();
        Task Run(string? copy) => DeployInstanceStep.ForTestDeploy("row", new RecordingStep(target => seen.Add(target.PermanentResourceGroupName)), asInstance: true, copy)
            .RunAsync(context, new CapturingLog(), default);

        await Run(null);
        await Run("test02");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("test03"));

        Assert.Equal(["evetestrg", "evetest02rg"], seen);
    }

    // The copy's own factory is made by its first deploy, so its grant waits a run rather than failing one; anything unread still fails.
    [Theory]
    [InlineData("test02", false, true, "a further copy whose factory is not made yet")]
    [InlineData("test02", true, false, "a further copy whose factory could not be read")]
    [InlineData(null, false, false, "the first copy, which has been deployed")]
    public void OnlyAFurtherCopysMissingFactoryWaits(string? copy, bool unreadable, bool waits, string equivalenceClass)
    {
        var prod = DeployContexts.Prod() with { GitHubDeployPrefix = "eve", TestCopies = ["test02"] };
        var context = (copy is null ? prod.AsTestDeploy() : prod.AsTestCopy(copy)!).ForGitHubDeploy();

        Assert.True(waits == DeployRoleAssignment.WaitsForFirstDeploy(context, new RoleAssignmentGranteeRead(null, unreadable, "")), equivalenceClass);
    }

    private sealed class RecordingStep(Action<DeployContext> ran) : IDeployStep
    {
        public string Id => "recording";
        public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken) => Task.FromResult(DeployStepPresence.Exists("recorded"));
        public Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
        {
            ran(context);
            return Task.FromResult(DeployStepResult.Ok("recorded"));
        }
    }

    // Only a name of the shape test02 makes a copy, so no other word in the settings becomes a prefix in Azure.
    [Theory]
    [InlineData("""{"testCopies":["test02","test03"]}""", "test02,test03", "two copies")]
    [InlineData("""{"testCopies":["test02","test02"]}""", "test02", "one named twice")]
    [InlineData("""{"testCopies":["eve",""," Test04"]}""", "", "prod's own prefix, a blank and a name in capitals")]
    [InlineData("{}", "", "no list")]
    public void TheTestCopiesAreReadFromOneListOfNames(string declared, string expected, string equivalenceClass)
        => Assert.True(expected == string.Join(",", DeployContextBuilder.TestCopyNames(System.Text.Json.Nodes.JsonNode.Parse(declared)!.AsObject())), equivalenceClass);

    // A branch's code runs as this identity before anyone approves it, so what it may write is listed whole: its own copy, its own part of what it
    // shares, and nothing on the gateway or on the live eve's group but the record of a deployment. decision-each-test-copy-signs-in-as-itself
    [Theory]
    [InlineData(null, "evetest", "the first copy")]
    [InlineData("test02", "evetest02", "a further copy")]
    public void ATestCopysOwnIdentityWritesOnlyItsOwnPart(string? copy, string prefix, string equivalenceClass)
    {
        var prod = DeployContexts.Prod() with { GitHubDeployPrefix = "eve", TestCopies = ["test02"] };
        var context = (copy is null ? prod.AsTestDeploy() : prod.AsTestCopy(copy)!).ForGitHubDeploy();
        var held = DeployManifest.Steps().Where(step => step.RoleAssignment?.Grantee == RoleAssignmentGrantee.TestCopyKey)
            .SelectMany(step => DeployAccess.Declared(DeployRoleAssignment.IdFor(RoleAssignmentGrantee.TestCopy, step.RoleAssignment!.Resource), context)).ToArray();
        string own = $"/subscriptions/{DeployContexts.SubscriptionId}/resourceGroups/{prefix}rg";
        string hub = $"{DeployAzureEventHub.NamespaceResourceId(prod)}/eventhubs/{prefix}-";
        string database = $"{DeployAzureDataExplorer.ClusterResourceId(prod)}/databases/{prefix}dedb";

        string[] writes =
        [
            $"Contributor {own}", $"Role Based Access Control Administrator {own}", $"{DeployCustomRole.Database.Name} {database}", $"Admin {database}",
            $"Contributor {hub}records", $"Contributor {hub}lexicon-jobs", $"Contributor {hub}benchmark-jobs",
            $"Contributor {DeployManifest.ArmIdFor("azure-call-handler-storage", context)}", $"Contributor {DeployManifest.ArmIdFor("azure-call-handler-network", context)}",
            $"{DeployCustomRole.SharedGroup.Name} /subscriptions/{DeployContexts.SubscriptionId}/resourceGroups/everg",
            $"Functions.Invoke {DeployManifest.ArmIdFor("azure-application-registration", context)}"
        ];
        Assert.True(writes.Order(StringComparer.Ordinal).SequenceEqual(held.Where(grant => grant.Role != "Reader").Select(grant => $"{grant.Role} {grant.Scope}").Order(StringComparer.Ordinal)), equivalenceClass);
        Assert.Equal(held.Length, DeployManifest.Resources(context).SelectMany(resource => resource.Grants).Count(grant => grant.Principal == RoleAssignmentGrantee.TestCopyKey));

        // It lives where it holds the small role alone, or Contributor on its own group would let it add a trust to itself that outlives the try.
        Assert.Equal($"/subscriptions/{DeployContexts.SubscriptionId}/resourceGroups/everg/providers/Microsoft.ManagedIdentity/userAssignedIdentities/{prefix}id", DeployGitHubDeployIdentity.IdentityResourceId(context));
    }

    // Each copy's identity is made and granted by a person's own rows, on the copy and never on prod, and the custom roles once for all of them.
    [Fact]
    public void EveryCopyGetsItsOwnIdentityFromAPersonsRows()
    {
        var declared = DeployManifest.Steps();
        var rows = declared.Where(step => step.Id is DeployGitHubDeployIdentity.TestCopyStepId or DeployCustomRole.SharedGroupStepId or DeployCustomRole.DatabaseStepId || step.RoleAssignment?.Grantee == RoleAssignmentGrantee.TestCopyKey).ToArray();

        Assert.Equal(6, rows.Length);
        Assert.All(rows, row => Assert.True(row.NeedsPerson && DeployStepCatalog.IsTestOnly(row, declared) && row.EachCopy == (row.Id is not (DeployCustomRole.SharedGroupStepId or DeployCustomRole.DatabaseStepId)), row.Id));
        Assert.Contains(DeployManifest.StepsWithCopies(["test02"]), row => row.Step.Id == "test02-deploy-own-identity");
    }

    // A role widened by hand reads as a different one, so the row writes it back.
    [Theory]
    [InlineData("", "", true, "as declared")]
    [InlineData(",\"Microsoft.Resources/deployments/cancel/action\"", "", false, "an action more, which would stop a deploy of the live eve")]
    [InlineData("", "\"x/read\"", false, "a data action, which it has none of")]
    public void TheTestCopyRoleIsReadWhole(string more, string data, bool matches, string equivalenceClass)
    {
        string actions = string.Join(",", DeployCustomRole.SharedGroup.Actions.Select(action => $"\"{action}\""));
        Assert.True(matches == DeployCustomRole.Matches(DeployCustomRole.SharedGroup, $"{{\"properties\":{{\"permissions\":[{{\"actions\":[{actions}{more}],\"dataActions\":[{data}]}}]}}}}"), equivalenceClass);
    }

    // The signer's role is its data actions alone, so one more would let the function app do more with the key than sign.
    [Theory]
    [InlineData("\"Microsoft.KeyVault/vaults/keys/read\",\"Microsoft.KeyVault/vaults/keys/sign/action\"", true, "as declared")]
    [InlineData("\"Microsoft.KeyVault/vaults/keys/read\",\"Microsoft.KeyVault/vaults/keys/sign/action\",\"Microsoft.KeyVault/vaults/keys/decrypt/action\"", false, "a data action more")]
    [InlineData("\"Microsoft.KeyVault/vaults/keys/read\"", false, "a data action less")]
    public void TheBackupSignersRoleSignsAndReadsAndNothingElse(string data, bool matches, string equivalenceClass)
        => Assert.True(matches == DeployCustomRole.Matches(DeployCustomRole.BackupSigner, $"{{\"properties\":{{\"permissions\":[{{\"actions\":[],\"dataActions\":[{data}]}}]}}}}"), equivalenceClass);

    // The function app is granted the one key and no more of the vault, a test copy nothing that reaches any key, and only a person's run makes any of it.
    [Fact]
    public void TheBackupKeyIsSignedWithByTheLiveFunctionAppAlone()
    {
        var live = DeployContexts.Prod();
        string row = DeployRoleAssignment.IdFor(RoleAssignmentGrantee.CallHandler, "Backup Signing Key");
        var grant = Assert.Single(DeployAccess.Declared(row, live));
        Assert.Equal((DeployCustomRole.BackupSigner.Name, $"{DeployManifest.ArmIdFor("azure-key-vault", live)}/keys/{DeployBackupSigningKey.KeyName(live)}"), (grant.Role, grant.Scope));
        Assert.Empty(DeployAccess.Declared(row, DeployContexts.TestCopy()));
        Assert.All(new[] { row, DeployBackupSigningKey.StepId, DeployCustomRole.BackupSignerStepId, DeployBackupCertificate.StepId },
            id => Assert.True(DeployManifest.Step(id).NeedsPerson, id));
    }

    // A test copy has no backup to sign, and a try must never reach for a key: each row skips before it signs in.
    [Fact]
    public async Task ATestCopyIsMadeNoBackupKeyRoleOrCertificate()
    {
        var copy = DeployContexts.TestCopy() with { BackupCertificate = "named" };
        Func<string, global::Azure.Core.TokenCredential> none = _ => throw new InvalidOperationException("signed in");
        IDeployStep[] steps = [new DeployBackupSigningKey(none), new DeployCustomRole(none, DeployCustomRole.BackupSignerStepId, DeployCustomRole.BackupSigner), new DeployBackupCertificate(none)];
        foreach (var step in steps)
            Assert.True((await step.RunAsync(copy, new CapturingLog(), CancellationToken.None)).WasSkipped, step.Id);
    }

    // The signing key must stay in the vault and only sign, and one that is anything else is reported rather than taken.
    [Theory]
    [InlineData("RSA", "\"sign\",\"verify\"", "", true, "as made, ARM leaving exportable out")]
    [InlineData("RSA", "\"verify\",\"sign\"", ",\"exportable\":false", true, "as made, exportable said false")]
    [InlineData("RSA", "\"sign\",\"verify\"", ",\"exportable\":true", false, "a key that can be exported")]
    [InlineData("RSA", "\"sign\",\"verify\"", ",\"enabled\":false", false, "a disabled key")]
    [InlineData("RSA", "\"sign\",\"verify\",\"decrypt\"", "", false, "a key that also decrypts")]
    [InlineData("oct", "\"sign\",\"verify\"", "", false, "another kind of key")]
    public void TheBackupSigningKeyIsReadWhole(string kind, string operations, string attributes, bool right, string equivalenceClass)
        => Assert.True(right == (DeployBackupSigningKey.Wrong($"{{\"properties\":{{\"kty\":\"{kind}\",\"keyOps\":[{operations}],\"attributes\":{{\"created\":1{attributes}}}}}}}") is null), equivalenceClass);

    // The grant on the whole parent goes only once every narrower one was already held, so the app never waits minutes on a role just made.
    [Theory]
    [InlineData(AccessGrantState.Held, AccessGrantState.Held, 1)] // both held before this run, so the one they replace goes, once
    [InlineData(AccessGrantState.Held, AccessGrantState.Absent, 0)] // one is about to be granted, so it waits for the next deploy
    [InlineData(AccessGrantState.Held, AccessGrantState.Unreadable, 0)] // an unread grant proves nothing, so nothing is taken away
    public void AWholeGrantIsTakenAwayOnlyOnceItsPartsWereHeld(AccessGrantState first, AccessGrantState second, int removed)
    {
        var whole = new AccessGrant("Sender", "/namespace", "why");
        AccessGrantRead Part(string hub, AccessGrantState state) => new(whole with { Scope = $"/namespace/eventhubs/{hub}", InPlaceOf = whole }, state, string.Empty);

        Assert.Equal(Enumerable.Repeat(whole, removed), DeployAccess.Replaced([Part("a", first), Part("b", second)]));
    }

    // A list at a scope also carries what is held above and other roles, none of which is this row's to take away.
    [Fact]
    public void OnlyTheAssignmentOfThatRoleAtThatScopeIsTakenAway()
    {
        const string list = """
            {"value":[
              {"id":"/ns/providers/a/1","properties":{"scope":"/ns","roleDefinitionId":"/roles/sender"}},
              {"id":"/ns/providers/a/2","properties":{"scope":"/ns","roleDefinitionId":"/roles/reader"}},
              {"id":"/group/providers/a/3","properties":{"scope":"/group","roleDefinitionId":"/roles/sender"}},
              {"id":"/ns/hub/providers/a/4","properties":{"scope":"/ns/hub","roleDefinitionId":"/roles/sender"}}]}
            """;

        Assert.Equal(["/ns/providers/a/1"], DeployArm.AssignmentIds(list, "/ns", "sender"));
    }

    // You are granted once, cluster-wide, rather than per database, because the deploy creates the tables as you.
    [Fact]
    public void YouAreGrantedAllDatabasesAdminOnTheCluster()
    {
        var grant = Assert.Single(DeployManifest.GrantsFor(DeployAzureDataExplorer.StepId, DeployContexts.Create()), candidate => candidate.GrantedBy == "role-assignment-you-data-explorer");

        Assert.Equal(("AllDatabasesAdmin", GrantMechanisms.DataExplorerCluster), (grant.Role, grant.Mechanism));
    }

    private static PermanentGrant[] KustoGrants(string rowId)
        => [.. DeployManifest
            .GrantsFor(DeployAzureDataExplorer.StepId, DeployContexts.Create())
            .Where(grant => grant.GrantedBy == rowId && grant.Mechanism == GrantMechanisms.Kusto)];
}

// The Data Factory's identity is granted on the Kusto plane by its own row: the pipelines' commands run as it.
public sealed class DataFactoryGrantTests
{
    // Declared by object id, the form ARM reports a managed identity in and the one the grant is made with first.
    [Fact]
    public void TheFactorysGrantsAreDeclaredByObjectIdOnTheKustoPlane()
    {
        var grants = DeployManifest
            .GrantsFor(DeployAzureDataExplorer.StepId, DeployContexts.Create())
            .Where(grant => grant.GrantedBy == "role-assignment-data-factory-data-explorer")
            .ToArray();

        Assert.NotEmpty(grants);
        Assert.All(grants, grant =>
        {
            Assert.Equal("object-id", grant.PrincipalForm);
            Assert.Equal(GrantMechanisms.Kusto, grant.Mechanism);
        });
    }

    // Cost Management Reader is assigned on the resource group itself; "self" would compose a provider path that is not the group's id.
    [Fact]
    public void TheCostReaderIsGrantedOnTheResourceGroupItself()
    {
        var context = DeployContexts.Create();
        var grant = Assert.Single(DeployAccess.Declared("role-assignment-data-factory-resource-group", context));

        Assert.Equal("Cost Management Reader", grant.Role);
        Assert.Equal(GrantMechanisms.Arm, grant.Mechanism);
        Assert.Equal($"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}", grant.Scope);
    }

    // The factory reads the admin key on the vault as Key Vault Secrets User, the read-only secret role, never an officer.
    [Fact]
    public void TheFactoryReadsTheVaultAndCannotWriteIt()
    {
        var context = DeployContexts.Create();
        var grant = Assert.Single(DeployAccess.Declared("role-assignment-data-factory-key-vault", context));

        Assert.Equal(("Key Vault Secrets User", DeployManifest.ArmIdFor("azure-key-vault", context)), (grant.Role, grant.Scope));
    }
}

// A reason is shown beside the setting it explains, so an unresolved {token} in it names a resource that does not exist under that name.
public sealed class ManifestReasonTokenTests
{
    // Any {token} that survived resolution. Prose braces are not used in reasons, so the pattern is the rule.
    private static readonly Regex Token = new(@"\{[A-Za-z][A-Za-z0-9]*\}", RegexOptions.Compiled);

    // A reason shown on Deploy carries no unresolved token, so the screen never reads a placeholder as the reason.
    [Fact]
    public void NoDisplayedReasonKeepsAToken()
    {
        DeployContext context = DeployContexts.Create();
        List<string> offenders = [];

        foreach (ManifestResource resource in DeployManifest.Resources(context))
        {
            foreach (PermanentSetting setting in resource.Settings)
            {
                if (Token.IsMatch(setting.Reason))
                    offenders.Add($"{resource.Id} / {setting.Path}: {Token.Match(setting.Reason).Value}");
            }

            foreach (PermanentGrant grant in resource.Grants)
            {
                if (Token.IsMatch(grant.Reason))
                    offenders.Add($"{resource.Id} / grant {grant.Role}: {Token.Match(grant.Reason).Value}");
            }
        }

        Assert.True(offenders.Count == 0, "unresolved tokens in displayed reasons: " + string.Join("; ", offenders));
    }

    // The resolution is real, not a strip: the prefix the deployment is actually using comes through.
    [Fact]
    public void AReasonNamingThePrefixReadsThisDeploymentsPrefix()
    {
        DeployContext context = DeployContexts.Create();

        IEnumerable<string> reasons = DeployManifest.Resources(context)
            .SelectMany(resource => resource.Settings.Select(setting => setting.Reason));

        Assert.Contains(reasons, reason => reason.Contains(context.PermanentPrefix, StringComparison.Ordinal));
    }

}
