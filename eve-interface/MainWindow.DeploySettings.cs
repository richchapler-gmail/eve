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

// The setting rows the Deploy tab shows under its steps: what is configured for models, identity, Data Explorer and Event Hub.
public sealed partial class MainWindow
{
    private readonly ObservableCollection<DeployRow> _aiModelRows = new();
    private readonly ObservableCollection<DeployRow> _identityRows = new();
    private readonly ObservableCollection<DeployRow> _dataExplorerRows = new();
    private readonly ObservableCollection<DeployRow> _eventHubRows = new();

    // Reads every surfaced setting through ConfigurationInspector so each row can report
    // which source won. Values produced by the most recent deploy are badged NEW.
    private void RefreshDeploy()
    {
        var inspector = new ConfigurationInspector(_authService);

        PopulateAiModelRows();
        PopulateIdentityRows(inspector);
        PopulateDataExplorerRows(inspector);
        PopulateEventHubRows();

        // The hand-authored box summarizes its rows the same way the step boxes do.
        IdentitySummaryTextBlock.Text = DeployRow.Summarize(_identityRows);

        AttachDeployRowsToSteps();

        // When these values were last read; not written during a deploy, where the running step matters more.
        if (!_isDeployRunning)
            SetDeployStatus($"Values read {DisplayClock.Clock(DateTimeOffset.Now)}.");
        ShowDeployRowResultsProblem();
    }

    // The one status area, on the footer: the running line beside its bar while a run goes on, Deploy's page line otherwise.
    private string _deployStatus = string.Empty;
    private int? _deployFooterActivity;

    private void SetDeployStatus(string text)
    {
        _deployStatus = text;
        if (_isDeployRunning && _deployFooterActivity is int activity)
            UpdateFooterActivity(activity, text);
        else
            SetFooterPageLine(AppTab.Deploy, text);
    }

    // One route, printed once, with the model the desktop sends as its Submit choice. See AiRoutes.
    // Submit's is the one printed because this row is about the answering route; the other four model calls are recorded on the turn.
    private void PopulateAiModelRows()
    {
        _aiModelRows.Clear();

        var seat = _lastAppliedModelRow[ModelCalls.Submit];
        var catalog = DeployManifest.Catalog();

        var lines = AiRoutes.Describe(
            // The route is the deployed function, not a dropdown, so this row is blank only when fnGenerate is not deployed.
            route: _generateClient == null ? null : AnsweringRouteId,
            endpoint: _generateClient?.InvokeUri,
            routeSource: _generateClient == null ? "deploy this step" : "deployed function",

            desktopModel: seat?.ModelId,
            desktopModelSource: seat == null ? "no model chosen" : $"Models, Response, {AnsweringModels.SourceOf(seat.ModelId, catalog.DefaultModel)}");

        foreach (var line in lines)
            _aiModelRows.Add(DeployRow.Create(line.Label, line.Value, line.Source));
    }

    // Only values a user can act on earn a row, and the source column only when it says where to change it.
    // Constants are code, and the client id and secret are shown in the fields below.
    private void PopulateIdentityRows(ConfigurationInspector inspector)
    {
        _identityRows.Clear();

        var client = inspector.ResolveIdentity(AzureAuthService.FunctionAppClientIdVariable, config => config.ClientId);

        // Explains permission failures during deployment, which is what this identity is used for
        // interactively.
        _identityRows.Add(DeployRow.Create(
            "Deploying as",
            _authService.FoundrySignedInUser,
            _authService.FoundrySignedInUser == null ? "not authenticated" : "interactive sign-in"));

        _identityRows.Add(DeployRow.Create(
            "Credential",
            _authService.Credential is not null ? "your sign-in" : "not signed in",
            client.HasValue ? client.SourceLabel : "deploy this step"));
    }

    private void PopulateDataExplorerRows(ConfigurationInspector inspector)
    {
        _dataExplorerRows.Clear();

        var transcripts = inspector.Resolve("MAAS_DATA_EXPLORER_TRANSCRIPTS_TABLE", config => config.DataExplorerTranscriptsTable, EveTables.Transcripts);

        // The log table is not resolved through the inspector because it is not configuration.
        // See eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.
        string logsTable = LogQuery.ResolveTableName();
        bool logsOverridden = !string.Equals(logsTable, EveTables.Logs, StringComparison.Ordinal);

        // The table list comes from EveTables.
        _dataExplorerRows.Add(DeployRow.Create(
            "Tables read",
            string.Join(", ", EveTables.DesktopReads(transcripts.Value ?? EveTables.Transcripts, logsTable)),
            logsOverridden ? "environment variable" : transcripts.SourceLabel));

        // Health, not configuration: this is what explains an empty Logs or Transcripts tab.
        _dataExplorerRows.Add(DeployRow.Create(
            "Read stores",
            $"transcripts {(_transcriptStore == null ? "unavailable" : "ready")}, logs {(_logStore == null ? "unavailable" : "ready")}",
            "runtime-resolved"));
    }

    private void PopulateEventHubRows()
    {
        _eventHubRows.Clear();

        var writer = _sendEvent;

        // The namespace and event hub are editable fields on the box, not rows. The resolved
        // namespace is what fails DNS when a deployment is replaced, so it stays.
        _eventHubRows.Add(DeployRow.Create("Namespace", writer?.FullyQualifiedNamespace, writer == null ? "not initialized" : "runtime-resolved"));
        _eventHubRows.Add(DeployRow.Create("Writer", writer == null ? "unavailable" : "ready", "runtime-resolved"));
    }

    // Filters as you type, with no submit or debounce: the tree is about ninety rows and a substring test per row costs less than a timer.
    private void DeployFilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string term = DeployFilterTextBox.Text ?? string.Empty;

        if (string.Equals(term, _deployFilter, StringComparison.Ordinal))
            return;

        _deployFilter = term;
        RefreshDeployRows();
    }

    // Each resource box shows the settings that describe it: runtime values as editable fields, read-only rows behind a collapsed Properties section.
    // Identity and Storage stay hand-authored because they sit beside interactive controls.
    private void AttachDeployRowsToSteps()
    {
        _foundryRow?.SetInfoRows(_aiModelRows);
        _dataExplorerRow?.SetInfoRows(_dataExplorerRows);
        _eventHubRow?.SetInfoRows(_eventHubRows);

        AttachDeploySettingsToSteps();
    }

    // The values eve consumes at runtime, each attached to the resource that produces it, seeded from the last deployment and editable by hand.
    // Committing one writes the local config and reconnects.
    private void AttachDeploySettingsToSteps()
    {
        // Foundry and the Event Hub are top-level boxes, so their settings sit one size below a 14pt header.
        double topLevel = DeploySetting.TopLevelFontSize;

        _foundryRow?.SetSettings(
        [
            new DeploySetting("Host", _foundryHost, false, "https://<account>.services.ai.azure.com", topLevel, value =>
                CommitSetting("foundryHost", "Foundry host", value)),
            new DeploySetting("Project", _foundryProject, false, DefaultFoundryProject, topLevel, value =>
                CommitSetting("foundryProjectName", "Foundry project", value))
        ]);

        _eventHubRow?.SetSettings(
        [
            new DeploySetting("Event hub", ResolveEventHubName(), false, DeployAzureEventHub.EventHubName, topLevel, value =>
                CommitSetting("eventHubName", "Event hub", value)),
            new DeploySetting("Namespace", ResolveEventHubNamespace(), false, "<namespace>.servicebus.windows.net", topLevel, value =>
                CommitSetting("eventHubNamespace", "Event Hubs namespace", value))
        ]);
    }
}
