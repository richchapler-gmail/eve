using maas.Deploy;

namespace maas.Tests;

// Guards dependency behavior by building the same deploy-step rows the Deploy page draws.
// See eve-documentation/DECISIONS.md#decision-the-deploy-tree-is-the-execution-plan.
public sealed class DeployTreeEdgeTests
{

    // Ticking a child shows its parents as partly ticked without running them, so selecting one row never deploys its parents.
    [Fact]
    public void ChildSelectionMakesAncestorsMixedWithoutSelectingTheirExecutableRows()
    {
        var leaf = new DeploySelection();
        var parent = new DeploySelection().WithChildren(leaf);
        var root = new DeploySelection().WithChildren(parent);
        var changes = new List<string?>();
        root.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        Assert.False(root.Selected);
        Assert.Equal(false, DeploySelection.AllChecked([root]));
        leaf.Selected = true;

        Assert.True(leaf.Selected);
        Assert.False(parent.Selected);
        Assert.False(root.Selected);
        Assert.Null(parent.IsChecked);
        Assert.Null(root.IsChecked);
        Assert.Null(DeploySelection.AllChecked([root, new DeploySelection()]));
        Assert.Equal([nameof(DeploySelection.IsChecked)], changes);
        leaf.Selected = false;
        Assert.Equal(false, root.IsChecked);
        Assert.Equal(2, changes.Count);
    }

    // Ticking a parent ticks its children, and the box's third state never changes a selection by itself.
    [Fact]
    public void CheckingParentPropagatesAndNullDoesNotChangeSelection()
    {
        var leaf = new DeploySelection();
        var child = new DeploySelection().WithChildren(leaf);
        var root = new DeploySelection().WithChildren(child);

        root.IsChecked = true;
        Assert.All(new[] { root, child, leaf }, selection => Assert.True(selection.Selected));
        root.IsChecked = null;
        Assert.Equal(true, root.IsChecked);
        child.Selected = false;
        Assert.Null(root.IsChecked);
        Assert.True(root.Selected);
        Assert.True(leaf.Selected);
        root.IsChecked = false;
        Assert.All(new[] { root, child, leaf }, selection => Assert.False(selection.Selected));
    }

    // A row that appears only once settings load, such as the model step, must take the tick around it or Deploy All skips it.
    [Theory]
    [InlineData(false, true, true, false)] // A row the person unticked stays unticked
    [InlineData(true, false, false, true)] // A row the person ticked stays ticked
    [InlineData(null, true, false, true)] // A new child takes its parent's tick
    [InlineData(null, false, true, false)] // A new child of an unticked parent stays unticked
    [InlineData(null, null, true, true)] // A new top-level row is ticked when everything was
    [InlineData(null, null, false, false)] // A new top-level row is unticked otherwise
    public void ARebuiltTreeKeepsTicksAndGivesNewRowsTheTickAroundThem(bool? previous, bool? parent, bool everything, bool expected)
        => Assert.Equal(expected, DeploySelection.Restored(previous, parent, everything));

    // Select All and Clear All reach every row, roots and descendants alike.
    [Fact]
    public void SelectAllAndClearAllIncludeEveryRootAndDescendant()
    {
        var leaf = new DeploySelection();
        var first = new DeploySelection().WithChildren(leaf);
        var second = new DeploySelection();
        var appRegistration = new DeploySelection();
        DeploySelection[] rows = [appRegistration, first, leaf, second];

        DeploySelection.SetAll(rows, true);
        Assert.All(rows, selection => Assert.True(selection.Selected));
        Assert.Equal(true, DeploySelection.AllChecked(rows));
        second.Selected = false;
        Assert.Null(DeploySelection.AllChecked(rows));
        DeploySelection.SetAll(rows, false);
        Assert.False(leaf.Selected);
        Assert.All(rows, selection => Assert.False(selection.Selected));
        Assert.Equal(false, DeploySelection.AllChecked(rows));
        Assert.Equal(false, DeploySelection.AllChecked([]));
    }

    // A run takes the ticked rows in tree order when it starts, so ticking during a run does not change what it runs.
    [Fact]
    public void CapturedSelectionsKeepDfsOrderAndIgnoreLaterSelectionAndTreeChanges()
    {
        var child = new DeploySelection { Selected = true };
        var root = new DeploySelection().WithChildren(child);
        var last = new DeploySelection { Selected = true };
        var rows = new List<(string Id, DeploySelection Selection)>
        {
            ("root", root), ("child", child), ("last", last)
        };

        var captured = DeploySelection.CaptureSelected(rows, row => row.Selection);
        rows.Clear();
        root.IsChecked = true;
        child.Selected = false;
        last.Selected = false;
        Assert.Equal(["child", "last"], captured.Select(row => row.Id));
    }

    // A parent replaced children listens only to the new ones, so an old row cannot change its parent's box.
    [Fact]
    public void ReplacingChildrenDetachesOldParentNotificationsAndTracksNewChildren()
    {
        var oldChild = new DeploySelection();
        var newChild = new DeploySelection { Selected = true };
        var parent = new DeploySelection().WithChildren(oldChild).WithChildren(newChild);
        Assert.Null(parent.IsChecked);
        newChild.Selected = false;
        oldChild.Selected = true;
        Assert.Equal(false, parent.IsChecked);
        Assert.Same(newChild, Assert.Single(parent.Children));
    }

    // A row cannot be its own ancestor or have two parents, so the tree can always be walked.
    [Fact]
    public void SelectionTreeRejectsCyclesAndSharedChildren()
    {
        var child = new DeploySelection();
        var root = new DeploySelection().WithChildren(child);
        Assert.Throws<ArgumentException>(() => child.WithChildren(root));
        Assert.Throws<ArgumentException>(() => new DeploySelection().WithChildren(child));
        Assert.Throws<ArgumentException>(() => root.WithChildren(child, child));
        Assert.Same(child, Assert.Single(root.Children));
    }

    // Deploy All starts a row only once nothing it depends on, directly or through another row, is still to finish.
    [Theory]
    [InlineData("pipeline", "connection", true)] // a direct dependency still running holds the row back
    [InlineData("pipeline", "workspace", true)] // a dependency of a dependency still running holds it back too
    [InlineData("pipeline", "vault", false)] // an unfinished but unrelated row does not
    [InlineData("pipeline", "", false)] // nothing unfinished, so it starts
    public void ARowWaitsOnlyForUnfinishedRowsItDependsOn(string stepId, string unfinished, bool waits)
    {
        var directory = DeploySelection.Dependencies(
        [
            new("workspace", "Workspace", null, null, null),
            new("connection", "Connection", "workspace", null, null),
            new("pipeline", "Pipeline", null, "Connection", null),
            new("vault", "Vault", null, null, null)
        ]);
        var unfinishedIds = unfinished.Length == 0 ? new HashSet<string>() : new HashSet<string> { unfinished };

        Assert.Equal(waits, DeploySelection.WaitsOnUnfinished(stepId, directory, unfinishedIds));
    }

    // A row is unticked after a run only when it ran and was confirmed, so a failure stays ticked to run again.
    [Theory]
    [InlineData(DeployStepState.Confirmed, true, true)] // ran and confirmed: done
    [InlineData(DeployStepState.Confirmed, false, false)] // failed this run, whatever an earlier run confirmed: still to do
    [InlineData(DeployStepState.FailedToConfirm, true, false)] // ran but its readback did not confirm: still to do
    [InlineData(DeployStepState.NotProven, true, true)] // deployed and provable only by a later check: done
    [InlineData(DeployStepState.ConfigurationPending, true, false)] // ran, wrote nothing, waits on a Configure value: still to do
    public void ARowComesOffTheSelectionOnlyWhenItRanAndWasConfirmed(DeployStepState state, bool succeeded, bool untick)
        => Assert.Equal(untick, DeploySelection.UntickAfterRun(state, succeeded));

    // The factory and the Call Handler never wait on each other; the pipelines come after the code they post to and the role assignments they call with.
    // Built from deploy-manifest.json, the one declaration of every row and edge the Deploy tab draws.
    [Theory]
    [InlineData("azure-call-handler", "azure-data-factory", false)] // the Call Handler names no caller, so it does not wait for the factory's identity
    [InlineData("azure-data-factory", "azure-call-handler", false)] // the factory never waits on the Call Handler, so the two cannot deadlock
    [InlineData("azure-data-factory", "azure-call-handler-code", false)] // nor on the code the pipelines post to
    [InlineData(FactoryDataExplorer, "data-explorer-table-learnstate", false)] // the factory holds no table grant, so its database roles wait on no table
    [InlineData("data-explorer-table-learnstate", "role-assignment-you-data-explorer", true)] // tables are created as you, after your cluster role
    [InlineData("azure-anthropic-key", "role-assignment-you-key-vault", true)] // you write the key only once you may
    [InlineData("azure-call-handler-code", "role-assignment-call-handler-storage", true)] // publishing reads the package as the app's own identity
    [InlineData("data-explorer-event-hub-connection", "role-assignment-data-explorer-event-hub", true)] // the connection reads the hub as the cluster
    [InlineData("data-factory-costs-pipeline", "role-assignment-data-factory-resource-group", true)] // the proving capture queries Cost Management as the factory
    [InlineData("data-factory-costs-pipeline", "role-assignment-data-factory-key-vault", true)] // and reads the admin key as the factory
    [InlineData("data-factory-costs-pipeline", "data-explorer-table-azurecosts", true)] // and appends to the table it captures into
    [InlineData("data-factory-costs-pipeline", "azure-anthropic-admin-key", false)] // the optional key never holds the capture back
    [InlineData("data-factory-fold-pipeline", FactoryDataExplorer, true)] // the fold replaces SilverChunks as the factory, which needs its admin role
    [InlineData("data-factory-fold-pipeline", "data-explorer-function-fold_chunks", true)] // and calls the function that folds
    [InlineData("data-factory-fold-pipeline", "data-explorer-table-silverchunks", true)] // into the table it replaces
    [InlineData("data-factory-trial-pipeline", "azure-call-handler-code", true)] // the job advances through evaluate-run-step, which the code publishes
    [InlineData("data-factory-trial-pipeline", FactoryCallHandler, true)] // and calls it as the factory, which needs the invoke role
    [InlineData("data-factory-trial-pipeline", "data-explorer-table-trialsteps", true)] // and the function writes each step to a table that exists
    [InlineData("data-factory-trial-pipeline", "data-explorer-table-runs", true)] // and its last trial writes the run to a table that exists
    [InlineData("azure-anthropic-admin-key", "role-assignment-you-key-vault", true)] // you write the admin key only once you may
    [InlineData(DeployModelRates.StepId, "data-explorer-table-rates", true)] // prices are appended only to a Rates table that exists
    public void TheManifestOrdersTheRowsThatDependOnEachOther(string stepId, string dependency, bool waits)
    {
        var directory = DeploySelection.Dependencies(ManifestRows());

        Assert.Equal(waits, DeploySelection.WaitsOnUnfinished(stepId, directory, new HashSet<string> { dependency }));
    }

    // A row that reaches itself through its own dependencies is one Deploy All waits on forever.
    [Fact]
    public void NoManifestRowDependsOnItself()
    {
        var directory = DeploySelection.Dependencies(ManifestRows());

        foreach (var (id, dependencies) in directory)
        {
            Assert.False(
                dependencies.Any(dependency => DeploySelection.WaitsOnUnfinished(dependency, directory, new HashSet<string> { id })),
                $"{id} depends on itself through its dependencies");
        }
    }

    // Ids and titles are what edges and results are written against, so neither may repeat.
    [Fact]
    public void EveryManifestRowHasItsOwnIdAndTitle()
    {
        var rows = ManifestRows();

        Assert.Equal(rows.Count, rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(rows.Count, rows.Select(row => row.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // A role row's id is the one DeployRoleAssignment answers for its grantee and resource, or the row would report under one id and record under another.
    [Fact]
    public void EveryRoleAssignmentRowAnswersToItsManifestId()
    {
        var roles = DeployManifest.Steps().Where(step => step.RoleAssignment is not null).ToArray();

        // A row for the instance GitHub deploys is the desktop's row of the same work, named for that instance.
        Assert.NotEmpty(roles);
        Assert.All(roles, step => Assert.Equal(
            step.Id,
            (step.Instance is null ? "" : "github-deploy-") +
            new DeployRoleAssignment(_ => null!, RoleAssignmentGrantee.ForKey(step.RoleAssignment!.Grantee, () => null), step.RoleAssignment.Resource).Id));
    }

    // The desktop and eve-deploy share one order: a row starts only after what it depends on finishes, and one whose dependency failed is reported, not run.
    [Fact]
    public async Task TheSchedulerRunsARowAfterItsDependencyAndReportsOneItBlocks()
    {
        var dependencies = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["group"] = [],
            ["vault"] = ["group"],
            ["secret"] = ["vault"]
        };
        var events = new List<string>();
        var failed = new HashSet<string>(StringComparer.Ordinal);

        await DeployScheduler.RunAsync(
            new[] { "secret", "vault", "group" },
            dependencies,
            parallelSteps: 3,
            new DeployScheduler.Hooks<string, bool>(
                id => id,
                id => dependencies[id].FirstOrDefault(failed.Contains) is { } dependency ? $"{dependency} failed" : null,
                id => { events.Add("run " + id); return Task.FromResult(id != "vault"); },
                (id, reason) => events.Add($"{id}: {reason}"),
                (id, succeeded) => { if (!succeeded) failed.Add(id); }),
            default);

        Assert.Equal(new[] { "run group", "run vault", "secret: Not attempted: vault failed" }, events.ToArray());
    }

    private const string FactoryDataExplorer = "role-assignment-data-factory-data-explorer";
    private const string FactoryCallHandler = "role-assignment-data-factory-call-handler";

    // Every row the manifest declares, with the generated table and function rows in place; the model rows name no edges and are left out.
    // DeploySelection.Dependencies throws on an edge naming no row, so building the directory is itself the check that every edge resolves.
    private static IReadOnlyList<DeployDependencyRow> ManifestRows()
    {
        var declared = DeployManifest.Steps();

        IDeployStep[] Generated(string? kind) => kind switch
        {
            "data-explorer-tables" => DataExplorerTables.Tables().Select(table => (IDeployStep)new DeployDataExplorerTable(_ => null!, table.Name)).ToArray(),
            "data-explorer-functions" => DataExplorerTables.FunctionNames().Select(name => (IDeployStep)new DeployDataExplorerFunction(_ => null!, name)).ToArray(),
            _ => []
        };

        var generated = declared.Where(step => step.Generate is not null).ToDictionary(step => step.Id, step => Generated(step.Generate));
        var rows = new List<DeployDependencyRow>();

        foreach (var step in declared)
        {
            if (step.Generate is not null)
            {
                rows.AddRange(generated[step.Id].Select(row => new DeployDependencyRow(row.Id, row.Title, step.Parent, row.AlsoRequires, row.RequiredBy)));
                continue;
            }

            var requiredBy = step.RequiredBy.Concat(step.RequiredByGenerated.SelectMany(id => generated[id]).Select(row => row.Title)).ToArray();
            rows.Add(new DeployDependencyRow(step.Id, step.Title, step.Parent, DeployManifestStep.Join(step.AlsoRequires), DeployManifestStep.Join(requiredBy)));
        }

        return rows;
    }

    // A row's dependencies are its parent, what it names and what names it, so nothing it needs runs after it.
    [Fact]
    public void DependencyDirectoryCombinesParentsCrossBranchRequirementsAndReverseEdgesInPlace()
    {
        DeployDependencyRow[] rows =
        [
            new("group", "Group", null, null, null),
            new("consumer", "Consumer", "group", "Provider", null),
            new("provider", "Provider", null, null, "Consumer"),
            new("secret", "Secret", null, null, "Consumer")
        ];
        var directory = DeploySelection.Dependencies(rows);
        Assert.Equal(rows.Select(row => row.Id), directory.Keys);
        Assert.Equal(["group", "provider", "secret"], directory["consumer"]);
        Assert.Empty(directory["provider"]);
        Assert.Empty(directory["secret"]);
    }

    // A dependency not ticked blocks only when it has never succeeded, so a row can run alone once its parent has.
    [Fact]
    public void UntickedUnsuccessfulDependencyBlocksButPreviouslySuccessfulDependencyDoesNot()
    {
        var directory = DeploySelection.Dependencies(
        [
            new("parent", "Resource Group", null, null, null),
            new("child", "Workspace", "parent", null, null)
        ]);
        var titles = new Dictionary<string, string> { ["parent"] = "Resource Group", ["child"] = "Workspace" };
        var selected = new HashSet<string> { "child" };
        Assert.Equal("Resource Group not selected and has not succeeded",
            DeploySelection.BlockingReason("child", directory, selected, new HashSet<string>(), new HashSet<string>(), titles));
        Assert.Null(DeploySelection.BlockingReason("child", directory, selected,
            new HashSet<string> { "parent" }, new HashSet<string>(), titles));
    }

    // A dependent of a pending row says what the row is waiting for, rather than that it failed.
    [Fact]
    public void ADependentOfAPendingRowSaysWhatItIsWaitingFor()
    {
        var directory = DeploySelection.Dependencies(
        [
            new("gate", "Data Factory Access", null, null, null),
            new("costs", "Costs Pipeline", "gate", null, null)
        ]);
        var titles = new Dictionary<string, string> { ["gate"] = "Data Factory Access", ["costs"] = "Costs Pipeline" };
        var selected = new HashSet<string> { "gate", "costs" };
        var failed = new HashSet<string> { "gate" };

        Assert.Equal("waiting on Data Factory Access (2 RUNS PENDING)", DeploySelection.BlockingReason("costs", directory, selected,
            new HashSet<string>(), failed, titles, new Dictionary<string, string> { ["gate"] = "2 RUNS PENDING" }));
        Assert.Equal("Data Factory Access failed", DeploySelection.BlockingReason("costs", directory, selected,
            new HashSet<string>(), failed, titles));
    }

    // A resource that exists with no settings to check is confirmed and unblocks what depends on it.
    [Fact]
    public void ExistingResourceWithoutDeclaredSettingsConfirmsAndUnblocksItsDependent()
    {
        var existence = DeployStepPresence.Exists("resource exists; no settings are declared");
        DeployStepState state = DeployStepStatePolicy.FromPresence(existence.State);
        var directory = DeploySelection.Dependencies(
        [
            new("resource-group", "Azure Resource Group", null, null, null),
            new("dependent", "Log Analytics Workspace", "resource-group", null, null)
        ]);
        var selected = new HashSet<string> { "dependent" };
        var succeeded = DeployRowResults.DependencySucceeded(state, deployed: false)
            ? new HashSet<string> { "resource-group" }
            : new HashSet<string>();
        var titles = new Dictionary<string, string>
        {
            ["resource-group"] = "Azure Resource Group",
            ["dependent"] = "Log Analytics Workspace"
        };

        Assert.Equal(DeployStepState.Confirmed, state);
        Assert.Null(DeploySelection.BlockingReason("dependent", directory, selected, succeeded,
            new HashSet<string>(), titles));
    }

    // No row waits on Configure yet, so a stand-in step does: a step whose probe waits on a Configure value.
    private sealed class DeployNothingUntilConfigured : IDeployStep
    {
        public const string Reason = "no value is set on Configure";

        public string Id => "deploy-nothing-until-configured";

        public Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
            => Task.FromResult(DeployStepResult.Skipped(Reason));

        public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
            => Task.FromResult(DeployStepPresence.AwaitingConfiguration(Reason));
    }

    // A row waiting on a Configure value resolves to the one shared state, whatever the step; a hand step's wait does not.
    [Theory]
    [InlineData(true, DeployStepState.ConfigurationPending, "a wait on a Configure value")]
    [InlineData(false, DeployStepState.NotProven, "a wait on something a person does outside the app")]
    public async Task AConfigureWaitResolvesToConfigurationPending(bool waitsOnConfigure, DeployStepState expected, string equivalenceClass)
    {
        var presence = waitsOnConfigure
            ? await new DeployNothingUntilConfigured().CheckAsync(DeployContexts.Create(), CancellationToken.None)
            : DeployStepPresence.NotProven("the key is not in the vault").Awaiting("an Anthropic Admin API key in the vault");

        Assert.True(DeployStepStatePolicy.FromPresence(presence.State) == expected, equivalenceClass);
        Assert.True(DeployRowDisplay.Badge(DeployStepStatePolicy.FromPresence(presence.State), checking: false)
            == (waitsOnConfigure ? maas.Controls.BadgeState.ConfigurationPending : maas.Controls.BadgeState.NotProven), equivalenceClass);
    }

    // A row waits for a ticked dependency, and a dependency that fails now blocks it whatever it did before.
    [Fact]
    public void SelectedDependencyWaitsAndFailureOverridesPreviousSuccess()
    {
        var directory = DeploySelection.Dependencies(
        [
            new("provider", "Provider", null, null, "Consumer"),
            new("consumer", "Consumer", null, null, null)
        ]);
        var titles = new Dictionary<string, string> { ["provider"] = "Provider" };
        var selected = new HashSet<string> { "consumer", "provider" };
        Assert.Equal("Waiting for Provider; it has not succeeded",
            DeploySelection.BlockingReason("consumer", directory, selected, new HashSet<string>(), new HashSet<string>(), titles));
        Assert.Equal("Provider failed", DeploySelection.BlockingReason("consumer", directory, selected,
            new HashSet<string> { "provider" }, new HashSet<string> { "provider" }, titles));
    }

    // A row behind a failure names the row that failed, not the parent it waits on, so the cause is plain.
    [Fact]
    public void GrandchildNamesFailedCausalAncestorRatherThanWaitingForItsParent()
    {
        var directory = DeploySelection.Dependencies(
        [
            new("ancestor", "Resource Group", null, null, null),
            new("parent", "Data Explorer Cluster", "ancestor", null, null),
            new("child", "Data Explorer Database", "parent", null, null)
        ]);
        var titles = new Dictionary<string, string> { ["ancestor"] = "Resource Group", ["parent"] = "Data Explorer Cluster" };
        Assert.Equal("Resource Group failed", DeploySelection.BlockingReason("child", directory,
            new HashSet<string> { "ancestor", "parent", "child" }, new HashSet<string>(),
            new HashSet<string> { "ancestor" }, titles));
    }

    // When two rows share a title, the one the dependent names is the one it depends on, not the first found.
    [Fact]
    public void DuplicateReverseTitlesUseTheDependentsDirectRequirementRatherThanFirstTitle()
    {
        var directory = DeploySelection.Dependencies(
        [
            new("unrelated", "Your Access", null, null, null),
            new("provider", "Foundry", null, null, "Your Access"),
            new("dependent", "Your Access", null, "Foundry", null)
        ]);
        Assert.Empty(directory["unrelated"]);
        Assert.Equal(["provider"], directory["dependent"]);
    }

    // A shared title is resolved by the row's parent, so a row depends on its own Account.
    [Fact]
    public void DuplicateDirectTitlesResolveOnlyWhenTheNamedParentProvidesContext()
    {
        var directory = DeploySelection.Dependencies(
        [
            new("other", "Account", null, null, null),
            new("parent", "Account", null, null, null),
            new("child", "Access", "parent", "Account", null)
        ]);
        Assert.Equal(["parent"], directory["child"]);
    }

    // A title that names two rows is reported with both, rather than guessed.
    [Fact]
    public void AmbiguousReverseDependencyTitlesAreReportedInsteadOfChoosingAFirstMatch()
    {
        var error = Assert.Throws<ArgumentException>(() => DeploySelection.Dependencies(
        [
            new("provider", "Foundry", null, null, "Your Access"),
            new("first", "Your Access", null, "Foundry", null),
            new("second", "Your Access", null, "Foundry", null)
        ]));
        Assert.Contains("Ambiguous dependency title 'Your Access'", error.Message);
        Assert.Contains("first, second", error.Message);
    }

    // A dependency on nothing, an ambiguous one or a missing parent is reported at once, rather than running a row that cannot work.
    [Fact]
    public void UnknownOrAmbiguousDirectDependencyAndMissingParentAreReported()
    {
        Assert.Throws<ArgumentException>(() => DeploySelection.Dependencies(
            [new("row", "Row", null, "Missing", null)]));
        Assert.Throws<ArgumentException>(() => DeploySelection.Dependencies(
            [new("row", "Row", "missing", null, null)]));
        Assert.Throws<ArgumentException>(() => DeploySelection.Dependencies(
        [
            new("first", "Account", null, null, null),
            new("second", "Account", null, null, null),
            new("row", "Row", null, "Account", null)
        ]));
    }

    // A row's name column holds only the name and its status goes in Comments, so a refusal is never read as the resource's name.
    [Fact]
    public void ResourceNameIsSeparateFromStatusAndConfirmedExistenceDoesNotSayFound()
    {
        string registrationName = DeployRowDisplay.Name(
            "azure-application-registration",
            hasHeldValue: true,
            value: "client-id-value",
            resourceName: "eveappregistration");
        string refused = DeployRowDisplay.Comments(DeployStepState.Error, "client-id-value - REFUSED: access denied");

        Assert.Equal("eveappregistration", registrationName);
        Assert.DoesNotContain("REFUSED", registrationName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("client-id-value", refused, StringComparison.Ordinal);
        Assert.Contains("REFUSED", refused, StringComparison.Ordinal);
        Assert.Equal(
            "evedatafactory",
            DeployRowDisplay.Name("azure-data-factory", hasHeldValue: true, value: "evedatafactory", resourceName: null));

        string existingComment = DeployRowDisplay.Comments(
            DeployStepState.Confirmed,
            "Found (nothing declared to check it against)");

        Assert.Equal("nothing declared to check it against", existingComment);
        Assert.DoesNotContain("found", existingComment, StringComparison.OrdinalIgnoreCase);
    }

    // The badge already says Confirmed and the Name column already carries the name, so a confirmed comment keeps only what adds to them.
    [Theory]
    [InlineData("Found evevault", "evevault", "")] // the comment is only the name, so there is no comment
    [InlineData("Confirmed", "evevault", "")] // the comment is only the verdict
    [InlineData("Found evevault (nothing declared to check it against)", "evevault", "nothing declared to check it against")] // the name inside a longer comment
    [InlineData("Found evevaultbackup", "evevault", "evevaultbackup")] // a longer name that starts with this one is not this one
    [InlineData("Found evevault", "", "evevault")] // a row with no name keeps what the probe said
    [InlineData("Call Handler on Event Hub, 1 grant", "Event Hub", "Call Handler on Event Hub, 1 grant")] // a role row's name is what its grants are on, so it stays
    [InlineData("https://eveapimanagement.azure-api.net", "eveapimanagement", "https://eveapimanagement.azure-api.net")] // the name as a host's first label stays
    [InlineData("eveeventhub.servicebus.windows.net/records", "eveeventhub", "eveeventhub.servicebus.windows.net/records")] // the name followed by its domain stays
    public void AConfirmedCommentDoesNotRepeatTheName(string status, string name, string expected)
        => Assert.Equal(expected, DeployRowDisplay.Comments(DeployStepState.Confirmed, status, name));

    // A confirmed row's comment is emptied by the rule above, and an empty cell must carry no tooltip, which WinUI draws as an empty white box.
    [Theory]
    [InlineData("Found evevault", "evevault", null)] // the comment emptied to nothing: no tooltip
    [InlineData("Found evevault (warm)", "evevault", "warm")] // a comment left over: it is the tooltip
    public void AnEmptiedCommentCarriesNoTooltip(string status, string name, string? expected)
        => Assert.Equal(expected, DeployRowDisplay.Tooltip(DeployRowDisplay.Comments(DeployStepState.Confirmed, status, name)));

    // Expanded detail starts under the row's own indent and keeps the same right edge.
    [Theory]
    [InlineData(1000, 0, 1000)] // a top-level row keeps the whole width
    [InlineData(1000, 3, 946)] // three levels down gives up three indents
    [InlineData(30, 3, 0)] // a width narrower than the indent never goes negative
    public void ExpandedDetailIsIndentedWithItsRow(double detailWidth, int depth, double expected)
        => Assert.Equal(expected, DeployColumnLayout.IndentedDetailWidth(detailWidth, depth));

    // A row's box starts under its indent, so its type cell gives up the indent and the columns after it keep the header's lines.
    [Theory]
    [InlineData(240, 0, 240)] // a top-level row keeps the whole cell
    [InlineData(240, 2, 204)] // two levels down gives up two indents
    [InlineData(30, 3, 0)] // a cell narrower than the indent never goes negative
    public void AnIndentedRowsTypeCellGivesUpItsIndent(double width, int depth, double expected)
        => Assert.Equal(expected, DeployColumnLayout.IndentedResourceTypeWidth(width, depth));

    // A row whose name is not known shows none, and why it did not run stays in Comments.
    [Fact]
    public void UnknownResourceNameIsBlankAndItsStatusStaysInComments()
    {
        string name = DeployRowDisplay.Name("action", hasHeldValue: false, value: null, resourceName: null);
        string comments = DeployRowDisplay.Comments(
            DeployStepState.Unconfirmed,
            "Not attempted: Azure Resource Group failed");

        Assert.Equal(string.Empty, name);
        Assert.Equal("Not attempted: Azure Resource Group failed", comments);
    }

    // Dependents are listed by their names, or their type when the name is not known yet.
    [Fact]
    public void DependentsUseActualNamesAndFallBackToTheirTypeWhenNameIsUnknown()
    {
        var dependencies = DeploySelection.Dependencies(
        [
            new("group", "Resource Group", null, null, null),
            new("factory", "Data Factory", "group", null, null),
            new("function", "Function", "group", null, null)
        ]);
        var dependentIds = dependencies
            .Where(pair => pair.Value.Contains("group", StringComparer.Ordinal))
            .Select(pair => pair.Key);

        Assert.Equal(["factory", "function"], dependentIds);
        Assert.Equal(
            ["evedatafactory", "Function"],
            new[]
            {
                DeployDependencyNames.DisplayName("evedatafactory", "Data Factory"),
                DeployDependencyNames.DisplayName(null, "Function")
            });
    }

    // A row's headline puts its result and each detail on one piped line, so it reads at a glance.
    [Fact]
    public void DetailHeadlinePutsTheResultAndEachDetailOnOnePipedLine()
    {
        Assert.Equal(
            "eveappregistration | client id abc | Tenant 3e53",
            DeployRowDisplay.Headline("eveappregistration | client id abc", [("Tenant", "3e53")]));
        Assert.Equal("Tenant 3e53", DeployRowDisplay.Headline(null, [("Tenant", "3e53")]));
    }

    // A type drops its qualifier only when the row's name says which one it is.
    [Fact]
    public void ResourceTypeDropsItsQualifierOnlyWhenTheRowHasAName()
    {
        Assert.Equal("App Registration", DeployRowDisplay.ResourceTypeLabel("App Registration (eve)", "eveappregistration"));
        Assert.Equal("Key Vault Secret (Anthropic)", DeployRowDisplay.ResourceTypeLabel("Key Vault Secret (Anthropic)", ""));
        Assert.Equal("Resource Group", DeployRowDisplay.ResourceTypeLabel("Resource Group", "eve"));
    }

    // The dependency cell shows how many rows a row needs, then how many need it.
    [Theory]
    [InlineData(0, 0, "")] // Neither direction: the cell stays blank
    [InlineData(2, 3, "2 | 3")] // Both directions, parents first
    [InlineData(0, 2, "0 | 2")] // A root with children still says it has no parent
    [InlineData(1, 0, "1 | 0")] // A leaf says nothing needs it
    public void DependencyCellShowsParentsThenChildren(int parents, int children, string expected)
        => Assert.Equal(expected, DeployDependencyNames.CountPairText(parents, children));

    // The Deploy header while a run goes on: how many rows are done of how many, what failed, and for how long.
    [Theory]
    [InlineData(61, 0, 0, 0, 0, 0, 3, "Deploying 0 of 61: elapsed 0:03s", "none started: every row is still queued")]
    [InlineData(35, 3, 23, 0, 0, 0, 161, "Deploying 23 of 61: elapsed 2:41s", "some running and none failed")]
    [InlineData(35, 3, 22, 0, 1, 0, 161, "Deploying 23 of 61: 1 failed, elapsed 2:41s", "some running and one failed")]
    [InlineData(30, 2, 26, 0, 1, 2, 200, "Deploying 29 of 61: 1 failed, 2 not attempted, elapsed 3:20s", "rows behind a failure are done and named not attempted")]
    [InlineData(0, 0, 58, 2, 1, 0, 3736, "Deploying 61 of 61: 1 failed, elapsed 1:02:16s", "all done, past an hour")]
    public void TheDeployHeaderCountsTheRunWhileItGoesOn(
        int queued, int running, int confirmed, int notConfirmed, int failed, int notAttempted, int elapsedSeconds, string expected, string equivalenceClass)
    {
        var phases = Phases(queued, running, confirmed, notConfirmed, failed, notAttempted);

        var progress = DeployRunProgress.Of(phases, TimeSpan.FromSeconds(elapsedSeconds));

        Assert.True(expected == progress.RunningLine("Deploying"), equivalenceClass);
    }

    // The Deploy header once the run has ended, until the next read replaces it.
    [Theory]
    [InlineData(0, 61, 0, 0, 0, false, "Deploy All finished 14:31:12 CDT: 61 confirmed", "every row confirmed")]
    [InlineData(0, 60, 0, 1, 0, false, "Deploy All finished 14:31:12 CDT: 60 confirmed, 1 failed", "one row failed")]
    [InlineData(0, 59, 2, 0, 0, false, "Deploy All finished 14:31:12 CDT: 59 confirmed, 2 not confirmed", "two rows ran and their check did not confirm them")]
    [InlineData(0, 10, 0, 0, 51, true, "Deploy All cancelled 14:31:12 CDT: 10 confirmed, 51 not attempted", "cancelled with rows never started")]
    [InlineData(3, 10, 0, 0, 0, true, "Deploy All cancelled 14:31:12 CDT: 10 confirmed, 3 unfinished", "cancelled with rows the run never reached")]
    public void TheDeployHeaderSaysHowTheRunEnded(
        int queued, int confirmed, int notConfirmed, int failed, int notAttempted, bool cancelled, string expected, string equivalenceClass)
    {
        var progress = DeployRunProgress.Of(Phases(queued, 0, confirmed, notConfirmed, failed, notAttempted), TimeSpan.FromMinutes(3));

        Assert.True(expected == progress.FinishedLine("Deploy All", "14:31:12 CDT", cancelled), equivalenceClass);
    }

    // A finished row counts as confirmed only on a Confirmed verdict.
    [Theory]
    [InlineData(false, DeployStepState.Confirmed, DeployRunRowPhase.Confirmed, "ran and its check confirmed it")]
    [InlineData(false, DeployStepState.Unconfirmed, DeployRunRowPhase.NotConfirmed, "ran, skipped or waits on a person, and nothing confirmed it")]
    [InlineData(false, DeployStepState.NotProven, DeployRunRowPhase.NotConfirmed, "ran and is provable only by a later check")]
    [InlineData(true, DeployStepState.Confirmed, DeployRunRowPhase.Failed, "failed this run, whatever an earlier run confirmed")]
    public void AFinishedRowIsCountedByItsVerdict(bool failed, DeployStepState state, DeployRunRowPhase expected, string equivalenceClass)
        => Assert.True(expected == DeployRunProgress.Finished(failed, state), equivalenceClass);

    // A row queued or running keeps the run's badge when the tab is opened and rows are seeded from the state file.
    [Theory]
    [InlineData(DeployStepState.Pending, true, "queued for this run")]
    [InlineData(DeployStepState.Running, true, "running in this run")]
    [InlineData(DeployStepState.Confirmed, false, "a verdict from an earlier read")]
    [InlineData(DeployStepState.Unconfirmed, false, "nothing known yet")]
    public void ARowInTheRunIsNotSeededFromTheStateFile(DeployStepState state, bool heldByRun, string equivalenceClass)
        => Assert.True(heldByRun == DeployStepStatePolicy.IsHeldByRun(state), equivalenceClass);

    // The run's tally counts only the rows given to this run, so an earlier run's failure is not counted again.
    [Fact]
    public void TheRunTallyCountsOnlyTheRowsTheRunWasGiven()
    {
        var tally = new DeployRunTally();
        tally.Begin(["earlier"]);
        tally.Set("earlier", DeployRunRowPhase.Failed);

        tally.Begin(["first", "second", "third"]);
        tally.Set("first", DeployRunRowPhase.Confirmed);
        tally.Set("second", DeployRunRowPhase.Running);
        tally.Set("not-in-the-run", DeployRunRowPhase.Failed);

        var progress = tally.Count(TimeSpan.FromSeconds(5));

        Assert.Equal((3, 1, 1, 0), (progress.Total, progress.Done, progress.Running, progress.Failed));
    }

    private static DeployRunRowPhase[] Phases(int queued, int running, int confirmed, int notConfirmed, int failed, int notAttempted)
        => Enumerable.Repeat(DeployRunRowPhase.Queued, queued)
            .Concat(Enumerable.Repeat(DeployRunRowPhase.Running, running))
            .Concat(Enumerable.Repeat(DeployRunRowPhase.Confirmed, confirmed))
            .Concat(Enumerable.Repeat(DeployRunRowPhase.NotConfirmed, notConfirmed))
            .Concat(Enumerable.Repeat(DeployRunRowPhase.Failed, failed))
            .Concat(Enumerable.Repeat(DeployRunRowPhase.NotAttempted, notAttempted))
            .ToArray();
}
