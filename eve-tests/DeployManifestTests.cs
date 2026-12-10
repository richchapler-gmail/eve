using maas.Data;
using maas.Deploy;
using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace maas.Tests;

// Exercises runtime interpretation of permanent-resource settings and their deployment metadata.
public sealed class DeployManifestTests
{
    private static DeployContext Context() => DeployContexts.Create();

    // Every deploy step in the code has a manifest row or is manifestless by rule, so no step deploys what the manifest does not declare.
    [Fact]
    public void EveryDeployStepTypeIsDeclaredOrExplicitlyManifestless()
    {
        var stepIds = typeof(DeployAzureCallHandlerCode).Assembly
            .GetTypes()
            .Where(type =>
                !type.IsAbstract &&
                typeof(IDeployStep).IsAssignableFrom(type) &&
                // Stand-in steps the tests declare compile into this assembly too, and are no step of Eve's.
                type.Namespace != typeof(DeployManifestTests).Namespace &&
                // One type per named row, whose id needs the name it was built with; their prefixes are manifestless by rule.
                type.Name is not ("DeployMicrosoftFoundryModel" or "DeployDataExplorerTable" or "DeployDataExplorerFunction" or "DeployRoleAssignment"))
            .Select(type => (string)type.GetProperty(nameof(IDeployStep.Id))!
                .GetValue(RuntimeHelpers.GetUninitializedObject(type))!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(stepIds);
        Assert.Empty(DeployStepManifest.FindUndeclaredSteps(stepIds, Context()));
    }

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

    // ---- the model catalog -------------------------------------------------------------------------

    // Only the latest of each family stays: a seat names the family, so an older one would be priced and never run.
    [Fact]
    public void TheCatalogHoldsOneModelPerFamilyAndMarksADefaultFamily()
    {
        var catalog = DeployManifest.Catalog();

        Assert.Equal(catalog.Models.Count, catalog.Families.Count);
        Assert.Contains(catalog.DefaultFamily, catalog.Families);
    }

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

    // ---- the Grafana dashboards ---------------------------------------------------------------------

    // Every dashboard file names the data source Deploy All adds, by its uid, and has a uid of its own, or Grafana would show it empty or
    // publish one over another.
    [Fact]
    public void EveryDashboardFileReadsTheDataExplorerDataSourceAndHasItsOwnUid()
    {
        var files = GrafanaDashboardFiles.All();

        Assert.NotEmpty(files);
        Assert.Equal(files.Count, files.Select(file => file.Uid).Distinct(StringComparer.Ordinal).Count());
        foreach (var file in files)
        {
            var panels = System.Text.Json.Nodes.JsonNode.Parse(file.Json)!["panels"]!.AsArray();
            Assert.All(panels, panel => Assert.Equal(GrafanaDashboardFiles.DataSourceUid, panel!["datasource"]!["uid"]!.GetValue<string>()));
        }
    }

    // A published dashboard carries its file's fingerprint, so the next deploy leaves it alone, and a changed file is published again.
    [Theory]
    [InlineData("""{"uid":"maas-test","title":"MaaS Test","panels":[]}""", true)]   // the same file
    [InlineData("""{"uid":"maas-test","title":"MaaS Test Changed","panels":[]}""", false)] // the file changed since
    public void APublishedDashboardIsCurrentOnlyForItsOwnFile(string fileNow, bool current)
    {
        var published = GrafanaDashboardFiles.Read("""{"uid":"maas-test","title":"MaaS Test","panels":[]}""");
        var body = GrafanaDashboardFiles.PublishBody(published);
        string live = new System.Text.Json.Nodes.JsonObject { ["dashboard"] = body["dashboard"]!.DeepClone() }.ToJsonString();

        Assert.Equal(current, GrafanaDashboardFiles.IsCurrent(live, GrafanaDashboardFiles.Read(fileNow)));
        Assert.True(body["overwrite"]!.GetValue<bool>());
    }

    // The data source reads the database as Grafana's own identity, so no secret is stored, and it is current only for this cluster.
    [Fact]
    public void TheDataSourceReadsAsGrafanasIdentityAndMatchesItsCluster()
    {
        var body = GrafanaDashboardFiles.DataSourceBody("https://example.westus3.kusto.windows.net/", "exampledatabase");

        Assert.Equal("msi", body["jsonData"]!["azureCredentials"]!["authType"]!.GetValue<string>());
        Assert.True(GrafanaDashboardFiles.DataSourceIsCurrent(body.ToJsonString(), "https://example.westus3.kusto.windows.net", "exampledatabase"));
        Assert.False(GrafanaDashboardFiles.DataSourceIsCurrent(body.ToJsonString(), "https://other.westus3.kusto.windows.net", "exampledatabase"));
    }

    // A page shows a Grafana panel alone, in the light theme, only where Deploy All recorded a Grafana address; otherwise it draws the piece itself.
    [Theory]
    [InlineData("https://example-abc.wus3.grafana.azure.com/", "https://example-abc.wus3.grafana.azure.com/d-solo/maas-words/panel?orgId=1&panelId=6&theme=light")] // the recorded address
    [InlineData(null, null)]                                       // no Grafana recorded yet
    [InlineData("http://example-abc.wus3.grafana.azure.com", null)] // not https
    public void AGrafanaPanelIsShownOnlyWhereGrafanaWasRecorded(string? endpoint, string? expected)
        => Assert.Equal(expected, maas.Data.GrafanaPanelAddress.For(endpoint, maas.Data.GrafanaPanelAddress.WordsDashboard, maas.Data.GrafanaPanelAddress.UniversalDependenciesPanel));

    // Every panel takes eve's one chart look as it is published: a parts bar becomes the ECharts panel drawn in ChartHues' colours, and a
    // panel naming no kind keeps its own type, framed out all the same.
    [Theory]
    [InlineData("""{"type":"barchart","maasStyle":"parts-bar","labelField":"Type","valueField":"Words"}""", GrafanaStyle.EChartsPanel)] // a parts bar
    [InlineData("""{"type":"table"}""", "table")]                                                                                        // no kind named
    public void EveryPanelTakesTheHouseStyle(string panelJson, string expectedType)
    {
        var panel = GrafanaStyle.Apply(System.Text.Json.Nodes.JsonNode.Parse(panelJson)!.AsObject());

        Assert.Equal(expectedType, panel["type"]!.GetValue<string>());
        Assert.True(panel["transparent"]!.GetValue<bool>());
        Assert.Null(panel[GrafanaStyle.KindProperty]);
        if (expectedType == GrafanaStyle.EChartsPanel)
            Assert.All(ChartHues.Hues.Select((_, index) => ChartHues.Hex(index)), hex => Assert.Contains(hex, panel["options"]!["getOption"]!.GetValue<string>(), StringComparison.Ordinal));
    }

    // A kind the style does not draw is refused at publish, rather than shown as an empty panel.
    [Fact]
    public void AnUnknownPanelKindIsRefused()
        => Assert.Throws<InvalidOperationException>(() => GrafanaStyle.Apply(System.Text.Json.Nodes.JsonNode.Parse("""{"maasStyle":"pie"}""")!.AsObject()));

    // The instance is checked for the plugin the house style draws with, since a template that adds it changes no setting the probe reads.
    [Theory]
    [InlineData("""{"properties":{"grafanaPlugins":{"volkovlabs-echarts-panel":{}}}}""", true)] // installed
    [InlineData("""{"properties":{"grafanaPlugins":{}}}""", false)]                              // none installed
    [InlineData("""{"properties":{}}""", false)]                                                 // an instance from before plugins were listed
    public void TheInstanceHoldsTheHouseStylesPlugin(string body, bool held)
        => Assert.Equal(held, DeployManagedGrafana.HoldsPlugin(body, GrafanaStyle.EChartsPanel));

    // Each lexicon has its own panel on the Words dashboard, found by its key; one the dashboard does not draw keeps the app's bar.
    [Theory]
    [InlineData("Brown", "https://example.grafana.azure.com/d-solo/maas-words/panel?orgId=1&panelId=9&theme=light")] // a lexicon the dashboard draws
    [InlineData("Unknown", null)]                                                                                     // one it does not
    public void EachLexiconHasItsOwnPanel(string key, string? expected)
        => Assert.Equal(expected, maas.Data.GrafanaPanelAddress.ForLexicon("https://example.grafana.azure.com", key));
}
