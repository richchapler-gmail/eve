using maas.Providers;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.ApplicationModel.DataTransfer;
using Azure.Core;
using maas.Azure;
using maas.Deploy;
using maas.Diagnostics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace maas;

// The Deploy tab's list: its rows, selection, columns, banner and header fields, and the result each row last recorded.
public sealed partial class MainWindow
{
    // One tree, because there is one resource group.
    private readonly ObservableCollection<DeployStepRow> _deploySteps = new();

    // The tree flattened depth-first, which is what the list renders; the tree stays the model.
    private readonly ObservableCollection<DeployTreeEntry> _deployRows = new();

    // The filter text is a field because many callers refresh the list and must leave it filtered.
    private string _deployFilter = string.Empty;

    // Held here rather than on the rows, because a reseed builds new rows and what the person expanded and collapsed lasts until the app restarts.
    private readonly DeployTreeCollapseChoices _deployCollapseChoices = new();

    // One layout measured from every row at once, because the rows are separate Grids. See DeployColumnLayout.
    private readonly DeployColumnLayout _deployColumns = new();

    private DeployStepRow? _foundryRow;
    private DeployStepRow? _dataExplorerRow;
    private DeployStepRow? _eventHubRow;
    private DeployStepRow? _appRegistrationRow;
    private Dictionary<string, DeployRowResult> _deployRowResults = new(StringComparer.Ordinal);
    private string? _deployRowResultsProblem;
    private string? _deployRowResultsSaveProblem;
    private bool _updatingDeploySelection;

    private async void DeployTab_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.OpenDeployAsync(
            () =>
            {
                ShowTab(AppTab.Deploy);
                ShowDeployParallelSteps();
            },
            () =>
            {
                LoadDeployAuthFields();
                RefreshDeploy();
            },
            SeedRowsFromKnownValues);
    }

    // Held as data rather than read off the controls, so a DeployContext can be built off the UI thread.
    // Kept in step with the boxes by their own TextChanged.
    private string _deployTenantId = string.Empty;
    private string _deploySubscriptionId = string.Empty;

    private void DeployTenantTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _deployTenantId = ((TextBox)sender).Text.Trim();

        // Typing a tenant is the other way it arrives, so the button follows the box as well as the
        // sign-in.
        RefreshDeploySelectionControls();

        ClearDeployBannerIfCauseIsGone();
        DeclareHeaderValue("tenantId", _deployTenantId);
    }

    private void DeploySubscriptionTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _deploySubscriptionId = ((TextBox)sender).Text.Trim();
        ClearDeployBannerIfCauseIsGone();
        DeclareHeaderValue("subscriptionId", _deploySubscriptionId);
    }

    // Only a value that differs is worth a file write; typing a character at a time would otherwise rewrite appsettings.json on every keystroke.
    private string? _lastDeclaredTenantId;
    private string? _lastDeclaredSubscriptionId;

    // The Deploy header is declared, so it is saved where every other declared value lives; a blank box clears rather than writes an empty string.
    private void DeclareHeaderValue(string key, string value)
    {
        ref string? last = ref key == "tenantId" ? ref _lastDeclaredTenantId : ref _lastDeclaredSubscriptionId;
        if (string.Equals(last, value, StringComparison.Ordinal))
            return;

        last = value;
        ClearLiveDeploymentRead();

        if (string.IsNullOrWhiteSpace(value))
            return;

        var values = new Dictionary<string, JsonNode?> { [key] = value };
        if (!DeclaredSettings.Update(values, out string failure))
            _log.Error($"{key} could not be saved to {DeclaredSettings.FileName}: {failure}");
    }

    // Derived rather than typed: it identifies a run for the state file's run field and a row's provenance.
    // Minted when Deploy All starts, otherwise read back off the state file.
    private string _deployTimestamp = string.Empty;

    // Never empty, because context.Validate() refuses an empty one; a process with no result file gets one minted.
    private string DeployTimestamp
        => _deployTimestamp.Length > 0
            ? _deployTimestamp
            : _deployTimestamp = GenerateDeployTimestamp();

    // The tree is the execution plan, not the dependency graph.
    // See eve-documentation/DECISIONS.md#decision-the-deploy-tree-is-the-execution-plan.
    private void LoadDeployRowResults()
    {
        try
        {
            _deployRowResults = DeployRowResults.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _deployRowResultsProblem = $"Could not read deploy row results: {ex.Message}";
            _log.Error(_deployRowResultsProblem);
            ShowDeployRowResultsProblem();
        }
    }

    private void SaveDeployRowResult(DeployStepRow row, string operation, bool dependencySucceeded)
    {
        _deployRowResults[row.Step.Id] = row.RecordResult(operation, dependencySucceeded, _deployActionTargetIdentity);
        try
        {
            if (_deployRowResultsProblem != null)
                throw new InvalidOperationException("The existing row-result file could not be read and will not be overwritten. Repair it before restarting Eve.");
            DeployRowResults.Write(_deployRowResults);
            _deployRowResultsSaveProblem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            _deployRowResultsSaveProblem = $"Could not save deploy row results: {ex.Message}";
            _log.Error(_deployRowResultsSaveProblem);
            ShowDeployRowResultsProblem();
        }
    }

    private void ShowDeployRowResultsProblem()
    {
        string? problem = _deployRowResultsSaveProblem ?? _deployRowResultsProblem;
        if (problem == null)
            return;
        SetDeployStatus(problem);
        ShowDeployBanner(problem, $"Row results remain in memory only. Repair {DeployRowResults.DefaultPath} before restarting Eve.");
    }

    private void DeploySelection_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        => RefreshDeploySelectionControls();

    private void RefreshDeploySelectionControls()
    {
        if (AutoDeployButton == null || ConfirmDeployButton == null || SelectAllDeployCheckBox == null)
            return;
        bool canRun = !_isDeployRunning && DeployStart.CanStart(_deployTenantId) && AllDeploySteps().Any(row => row.Selection.Selected);
        AutoDeployButton.IsEnabled = canRun;
        ConfirmDeployButton.IsEnabled = canRun;
        AutoDeployButton.Visibility = ConfirmDeployButton.Visibility = _isDeployRunning ? Visibility.Collapsed : Visibility.Visible;
        if (CancelDeployButton != null)
            CancelDeployButton.Visibility = _isDeployRunning ? Visibility.Visible : Visibility.Collapsed;
        SelectAllDeployCheckBox.IsEnabled = !_isDeployRunning;
        _updatingDeploySelection = true;
        try
        {
            SelectAllDeployCheckBox.IsChecked = DeploySelection.AllChecked(AllDeploySteps().Select(row => row.Selection));
        }
        finally
        {
            _updatingDeploySelection = false;
        }
    }

    private void SelectAllDeployCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingDeploySelection || _isDeployRunning)
            return;
        var rows = AllDeploySteps().Select(row => row.Selection).ToArray();
        DeploySelection.SetAll(rows, DeploySelection.AllChecked(rows) != true);
        RefreshDeploySelectionControls();
    }

    private void DeployStepCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: DeployStepRow row } checkBox)
            return;
        if (!_isDeployRunning)
            row.Selection.IsChecked = row.Selection.IsChecked != true;
        // Restoring the binding keeps later parent and Select all changes visible after a click.
        // Through the DataContext, not a fixed Source: the App Registration box is reused when the steps reload, and a fixed Source left it showing the old row.
        // The same path as the template's binding, because the DataContext is the row's view and the step is its Row.
        checkBox.SetBinding(Microsoft.UI.Xaml.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Microsoft.UI.Xaml.Data.Binding
            {
                Path = new PropertyPath("Row.Selection.IsChecked"),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });
        RefreshDeploySelectionControls();
    }

    private void InitializeDeploySteps()
    {
        if (_isDeployRunning)
        {
            _runtimeReconnectPending = true;
            return;
        }
        var previousSelection = AllDeploySteps().ToDictionary(row => row.Step.Id, row => row.Selection.Selected, StringComparer.Ordinal);
        bool everythingWasSelected = previousSelection.Count > 0 && previousSelection.Values.All(selected => selected);
        foreach (DeployStepRow row in AllDeploySteps())
            row.Selection.PropertyChanged -= DeploySelection_PropertyChanged;
        _deploySteps.Clear();

        // Every row, its place, title and edges come from deploy-manifest.json; the code here only says which class does each row's work.
        // eve-documentation/DECISIONS.md#decision-the-deploy-manifest-declares-every-row
        var work = new Dictionary<string, Func<IDeployStep>>(StringComparer.Ordinal)
        {
            ["azure-application-registration"] = () => new DeployAzureApplicationRegistration(GetDeployCredential, SaveApplicationRegistration),
            [DeployEveUsers.StepId] = () => new DeployEveUsers(GetDeployCredential, GetSignedInObjectId),
            ["azure-permanent-resource-group"] = () => new DeployPermanentResourceGroup(GetDeployCredential, GetPermanentResourceGroupName),
            ["azure-key-vault"] = () => new DeployKeyVault(GetDeployCredential, GetKeyVaultName),
            ["azure-anthropic-key"] = () => new DeployAnthropicKey(GetDeployCredential, GetKeyVaultName, GetPermanentPrefix),
            ["azure-anthropic-admin-key"] = () => new DeployAnthropicAdminKey(GetDeployCredential, GetKeyVaultName, GetPermanentPrefix),
            ["azure-data-explorer"] = () => new DeployAzureDataExplorer(GetDeployCredential),
            ["data-explorer-event-hub-connection"] = () => new DeployDataExplorerEventHubConnection(GetDeployCredential),
            [DeployDataExplorerExport.StepId] = () => new DeployDataExplorerExport(GetDeployCredential),
            [DeployModelRates.StepId] = () => new DeployModelRates(GetDeployCredential),
            ["azure-data-factory"] = () => new DeployAzureDataFactory(GetDeployCredential),
            ["data-factory-costs-pipeline"] = () => new DeployDataFactoryCostsPipeline(GetDeployCredential),
            ["data-factory-fold-pipeline"] = () => new DeployDataFactoryFoldPipeline(GetDeployCredential),
            [DeployDataFactoryTrialPipeline.StepId] = () => new DeployDataFactoryTrialPipeline(GetDeployCredential),
            [DeployDataExplorerSchema.StepId] = () => new DeployDataExplorerSchema(GetDeployCredential),
            ["azure-event-hub"] = () => new DeployAzureEventHub(GetDeployCredential),
            [DeployGitHubDeployIdentity.StepId] = () => new DeployGitHubDeployIdentity(GetDeployCredential),
            [DeployGitHubDeployResourceGroup.StepId] = () => new DeployGitHubDeployResourceGroup(GetDeployCredential),

            // The instance GitHub deploys gets what only a person may make; nothing of its is saved as this desktop's own.
            ["github-deploy-application-registration"] = () => new DeployAzureApplicationRegistration(GetDeployCredential, _ => { }),
            ["github-deploy-eve-users"] = () => new DeployEveUsers(GetDeployCredential, GetSignedInObjectId),
            [DeployAzureApiManagement.StepId] = () => new DeployAzureApiManagement(GetDeployCredential),
            [DeployApiManagementMcpServer.StepId] = () => new DeployApiManagementMcpServer(GetDeployCredential, GetSignedInObjectId, RunningBuild, () => _whatsNew),
            ["microsoft-foundry"] = () => new DeployMicrosoftFoundry(GetDeployCredential, SaveFoundryConnection),
            ["microsoft-foundry-project"] = () => new DeployMicrosoftFoundryProject(GetDeployCredential),
            ["azure-call-handler-storage"] = () => new DeployAzureCallHandlerStorage(GetDeployCredential, GetDeclaredStorageAccountName, SaveDeclaredStorageAccountName),
            ["azure-call-handler"] = () => new DeployAzureCallHandler(GetDeployCredential, SaveCallHandlerConnection),
            ["azure-call-handler-code"] = () => new DeployAzureCallHandlerCode(GetDeployCredential),
            [DeployDesktopPackage.StepId] = () => new DeployDesktopPackage()
        };

        // Rows built from data rather than declared one by one: each table, each shared function, each configured model.
        var generated = new Dictionary<string, Func<IReadOnlyList<DeployStepRow>>>(StringComparer.Ordinal)
        {
            ["data-explorer-tables"] = () => DataExplorerTables.Tables().Select(table => new DeployStepRow(new DeployDataExplorerTable(GetDeployCredential, table.Name))).ToArray(),
            ["data-explorer-functions"] = () => DataExplorerTables.FunctionNames().Select(name => new DeployStepRow(new DeployDataExplorerFunction(GetDeployCredential, name))).ToArray(),
            ["foundry-models"] = () => ReadFoundryModelSpecs().Select(spec => new DeployStepRow(new DeployMicrosoftFoundryModel(GetDeployCredential, spec))).ToArray()
        };

        var declared = DeployManifest.Steps();
        var generatedRows = declared
            .Where(step => step.Generate is not null)
            .ToDictionary(step => step.Id, step => generated.TryGetValue(step.Generate!, out var build)
                ? build()
                : throw new InvalidOperationException($"deploy-manifest.json asks to generate '{step.Generate}' and no code builds it."), StringComparer.Ordinal);

        var rowsById = new Dictionary<string, IReadOnlyList<DeployStepRow>>(StringComparer.Ordinal);

        foreach (var step in declared)
        {
            if (step.Generate is not null)
            {
                rowsById[step.Id] = generatedRows[step.Id];
                continue;
            }

            // A row that the generated rows wait on names them by their ids here, because their titles come from data.
            var row = step.RequiredByGenerated.Count == 0
                ? step
                : step with
                {
                    RequiredBy = [.. step.RequiredBy, .. step.RequiredByGenerated.SelectMany(id => generatedRows[id]).Select(generatedRow => generatedRow.Title)]
                };

            IDeployStep inner = step.RoleAssignment is { } assignment
                ? new DeployRoleAssignment(GetDeployCredential, RoleAssignmentGrantee.ForKey(assignment.Grantee, GetSignedInObjectId), assignment.Resource)
                : work.TryGetValue(step.Id, out var build)
                    ? build()
                    : throw new InvalidOperationException($"deploy-manifest.json declares the row '{step.Id}' and no code does its work.");

            // A row for the instance GitHub deploys does its work against that instance, under its own id.
            if (step.Instance == DeployManifestStep.GitHubDeployInstance)
                inner = DeployInstanceStep.ForGitHubDeploy(step.Id, inner);

            rowsById[step.Id] = [new DeployStepRow(new ManifestDeployStep(inner, row))];
        }

        // Children are attached in manifest order; a row's depth follows its parent's whenever the parent moves.
        foreach (var step in declared.Where(step => step.Parent is not null))
            rowsById[step.Parent!].Single().WithChildren([.. rowsById[step.Id]]);

        DeployStepRow RowFor(string id) => rowsById[id].Single();

        // Outside the resource group tree because an Entra application lives in the tenant.
        _appRegistrationRow = declared
            .Where(step => step.Placement == "tenant")
            .Select(step => RowFor(step.Id))
            .Single();
        AppRegistrationBox.DataContext = _appRegistrationRow;
        AppRegistrationPresenter.Content = new DeployTreeEntry(_appRegistrationRow, 0, isMirror: false);

        _foundryRow = RowFor("microsoft-foundry");
        _dataExplorerRow = RowFor("azure-data-explorer");
        _eventHubRow = RowFor("azure-event-hub");

        // Deploy All runs by the declared edges, not this order, so an ordering a row needs is stated on the row.
        // eve-documentation/DECISIONS.md#decision-the-deploy-tree-is-the-execution-plan
        foreach (var root in declared.Where(step => step.Parent is null && step.Placement != "tenant"))
            _deploySteps.Add(RowFor(root.Id));

        BuildDeployMirrors();

        // Built after the whole forest exists, because RequiredBy crosses root subtrees and a directory built from one of them would drop those edges.
        DeployStepRow.LinkResourceTypes(
            _appRegistrationRow == null ? _deploySteps : _deploySteps.Concat([_appRegistrationRow]));

        foreach (DeployStepRow row in AllDeploySteps())
        {
            row.Selection.WithChildren(row.Children.Select(child => child.Selection).ToArray());
            row.Selection.Selected = DeploySelection.Restored(
                previousSelection.TryGetValue(row.Step.Id, out bool selected) ? selected : null,
                row.Parent?.Selection.Selected,
                everythingWasSelected);
            row.Selection.PropertyChanged += DeploySelection_PropertyChanged;
            row.UseCollapseChoices(_deployCollapseChoices);
        }

        SeedRowsFromKnownValues();
        foreach (DeployStepRow row in AllDeploySteps())
            if (_deployRowResults.TryGetValue(row.Step.Id, out var result))
                row.RestoreResult(result);

        RefreshDeployRows();
        RefreshDeploySelectionControls();
    }

    // Depth-first, the dependency reading order, with each row mirrored under every other row it needs: eve-documentation/DECISIONS.md#decision-a-deploy-row-shows-under-everything-it-needs.
    // The filter opens everything and keeps a row only if it, a row under it or one of its mirrors matches.
    private void RefreshDeployRows()
    {
        foreach (DeployTreeEntry old in _deployRows)
            old.Detach();
        _deployRows.Clear();

        string? term = string.IsNullOrWhiteSpace(_deployFilter) ? null : _deployFilter;
        var drawn = DeployTreeCollapse.Flatten(
            _deploySteps,
            row => row.Children,
            row => DeployTreeCollapse.MirrorsShown(row.Parent, row.Mirrors),
            row => row.AreChildrenShown,
            term is null ? null : row => DeployRowFilter.Matches(row, term));

        foreach (var (row, depth, isMirror) in drawn)
        {
            row.UseColumns(_deployColumns);
            _deployRows.Add(new DeployTreeEntry(row, depth, isMirror,
                hasRowsBeneath: row.Children.Count > 0 || DeployTreeCollapse.MirrorsShown(row.Parent, row.Mirrors).Count > 0,
                collapsed: term is null && !row.AreChildrenShown));
        }

        _appRegistrationRow?.UseColumns(_deployColumns);

        WatchDeployBadges();
        MeasureDeployColumns();
    }

    private readonly HashSet<DeployStepRow> _deployBadgeWatched = [];
    private bool _deployMeasureQueued;

    // Status and Children are as wide as their widest badge, so a badge changing word re-measures the columns, once per burst of changes.
    // Every row is watched, collapsed or not, because a hidden row's badge is shown on the collapsed row above it.
    private void WatchDeployBadges()
    {
        var shown = AllDeploySteps().ToHashSet();
        if (_appRegistrationRow != null)
            shown.Add(_appRegistrationRow);

        foreach (DeployStepRow gone in _deployBadgeWatched.Where(row => !shown.Contains(row)).ToArray())
        {
            gone.PropertyChanged -= DeployBadgeChanged;
            _deployBadgeWatched.Remove(gone);
        }

        foreach (DeployStepRow row in shown.Where(_deployBadgeWatched.Add))
            row.PropertyChanged += DeployBadgeChanged;
    }

    private void DeployBadgeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(DeployStepRow.BadgeState) or nameof(DeployStepRow.BadgeText) or nameof(DeployStepRow.IsBusy)))
            return;
        if (_deployMeasureQueued)
            return;

        _deployMeasureQueued = true;
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            _deployMeasureQueued = false;

            // Only the columns are measured again: what is open is the owner's alone.
            // eve-documentation/DECISIONS.md#decision-the-deploy-tree-expands-and-collapses-only-when-rich-presses
            MeasureDeployColumns();
        });
    }

    // The widths are measured from the rows on screen, so filtering narrows the columns to the visible rows.
    private void MeasureDeployColumns()
    {
        if (DeployStepListBorder == null)
            return;

        double available = DeployStepListBorder.ActualWidth;

        // Before the first layout pass there is no width to share out. The floors already hold, so
        // the list renders correctly and SizeChanged measures it properly a moment later.
        if (available <= 0)
            return;

        IEnumerable<DeployColumnCell> measured = _deployRows.Select(entry => entry.ColumnCell());
        if (_appRegistrationRow != null)
            measured = measured.Append(_appRegistrationRow.ColumnCell());

        // The frame's border on both sides plus the ScrollViewer's padding, which is what the rows
        // are actually drawn inside.
        _deployColumns.Measure(measured, available, DeployListFramePadding);
    }

    // 1px of border each side, 10px of ScrollViewer padding each side.
    private const double DeployListFramePadding = 22;

    private void DeployStepList_SizeChanged(object sender, SizeChangedEventArgs e) => MeasureDeployColumns();

    private bool _showingDeployParallelSteps;

    // The slider and its number show what the next run will use; setting them is not a save.
    private void ShowDeployParallelSteps()
    {
        _showingDeployParallelSteps = true;
        DeployParallelStepsSlider.Minimum = DeployConcurrency.MinimumSteps;
        DeployParallelStepsSlider.Maximum = DeployConcurrency.MaximumSteps;
        DeployParallelStepsSlider.Value = ConfigureSettings.DeployParallelSteps;
        DeployParallelStepsTextBlock.Text = ConfigureSettings.DeployParallelStepsText;
        _showingDeployParallelSteps = false;
    }

    // A refused value is logged, and the slider returns to what the next run will actually use.
    private void DeployParallelStepsSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_showingDeployParallelSteps || DeployParallelStepsTextBlock is null)
            return;
        var result = ConfigureSettings.SaveDeployParallelSteps(((int)Math.Round(e.NewValue)).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!result.Accepted)
            _log.Warn(result.Reason);
        ShowDeployParallelSteps();
    }

    // Every step, flattened. The application registration comes first because everything downstream
    // authenticates as it, and it is rendered in its own box above the list rather than in the tree.
    private IEnumerable<DeployStepRow> AllDeploySteps()
        => (_appRegistrationRow == null ? Enumerable.Empty<DeployStepRow>() : [_appRegistrationRow])
            .Concat(_deploySteps.SelectMany(step => step.SelfAndDescendants()));

    // ---- the banner, the pin, and the theme ---------------------------------------------------------

    // One fact stated once above the list; anything shared belongs here and rows keep only what is theirs.
    // causeHolds is asked on every header edit, so a banner goes the moment the thing it complained about is fixed, rather than waiting for the next probe.
    private Func<bool>? _deployBannerCauseHolds;
    private bool _deployBannerShowsPrepare;

    private enum DeployBannerTone { Error, Success, Waiting }

    private void ShowDeployBanner(string message, string? detail, DeployBannerTone tone = DeployBannerTone.Error, Func<bool>? causeHolds = null)
    {
        DeployBannerTextBlock.Text = message;
        DeployBannerDetailTextBlock.Text = detail ?? string.Empty;
        DeployBannerDetailTextBlock.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        DeployBannerBorder.Visibility = Visibility.Visible;

        DeployBannerBorder.Background = new SolidColorBrush(tone switch
        {
            DeployBannerTone.Success => Color.FromArgb(0x33, 0x7A, 0xE0, 0xA6),
            DeployBannerTone.Waiting => Color.FromArgb(0x33, 0x7A, 0xB8, 0xF0),
            _ => Color.FromArgb(0x33, 0xFF, 0x8A, 0x8A)
        });

        _deployBannerCauseHolds = causeHolds;
        _deployBannerShowsPrepare = false;
    }

    private void HideDeployBanner()
    {
        DeployBannerBorder.Visibility = Visibility.Collapsed;
        _deployBannerCauseHolds = null;
        _deployBannerShowsPrepare = false;
    }

    // Called on every header edit and at the start of Deploy All, so a banner goes when its cause goes rather than waiting for the next probe.
    private void ClearDeployBannerIfCauseIsGone()
    {
        if (DeployBannerBorder.Visibility == Visibility.Visible && _deployBannerCauseHolds?.Invoke() == false)
            HideDeployBanner();
    }

    private void DeployStepExpand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeployTreeEntry { CanCollapse: true } entry })
        {
            entry.Row.AreChildrenShown = !entry.Row.AreChildrenShown;
            RefreshDeployRows();
        }
    }

    // Each row is mirrored under every row it needs other than those it already sits beneath.
    // Built once the whole forest exists, from the same dependency directory Deploy All orders by.
    private void BuildDeployMirrors()
    {
        var rows = _deploySteps.SelectMany(step => step.SelfAndDescendants()).ToArray();
        var mirrors = DeployTreeCollapse.Mirrors(rows, row => row.Step.Id, row => row.Parent, DeployDependencies());

        foreach (DeployStepRow row in rows)
            row.UseMirrors(mirrors[row]);
    }

    private void DeployStepExpander_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeployStepRow row })
            row.IsExpanded = !row.IsExpanded;
    }

    // The checked settings have their own expander nested inside the row's, so opening a row does
    // not also open the set.
    private void DeployStepSettingsExpander_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeployStepRow row })
            row.IsSettingsExpanded = !row.IsSettingsExpanded;
    }

    private void DeployStepGrantsExpander_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeployStepRow row })
            row.IsGrantsExpanded = !row.IsGrantsExpanded;
    }

    private void DeployStepEvidenceExpander_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeployStepRow row })
            row.IsEvidenceExpanded = !row.IsEvidenceExpanded;
    }

    // The running package's build, which the web interface's header shows; null when run unpackaged.
    private static string? RunningBuild()
    {
        try
        {
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
