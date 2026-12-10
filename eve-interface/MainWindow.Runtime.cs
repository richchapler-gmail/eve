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

// Binding the desktop to the deployed stack: the Foundry provider seat, the function app clients, the Data Explorer stores and the Event Hub writer.
public sealed partial class MainWindow
{
    private readonly ObservableCollection<string> _foundryDeploymentNames = new();

    // With nothing deployed or overridden the host falls back to evefoundry: eve-documentation/DECISIONS.md#decision-the-foundry-account-holds-no-text-model.
    private const string DefaultFoundryHost = "https://evefoundry.services.ai.azure.com";
    private const string DefaultFoundryProject = "proj-default";

    private string _foundryHost = DefaultFoundryHost;
    private string _foundryProject = DefaultFoundryProject;
    private string _foundryHostSource = "DefaultFoundryHost constant";
    private string _foundryProjectSource = "DefaultFoundryProject constant";

    // Re-reads config from disk and rebuilds every connection from it, so values produced by the
    // most recent deployment are actually used instead of the ones resolved at startup.
    private void ReconnectRuntime()
    {
        // Rebuilding bindings must wait until the run releases the tree it is executing.
        if (_isDeployRunning)
        {
            _runtimeReconnectPending = true;
            return;
        }
        _runtimeReconnectPending = false;
        _liveReadReconnectPending = false;

        // Rebuilding the desktop's own bindings is the desktop's work whoever asked, so its lines are typed `windows` even when a deploy calls this.
        using var narration = AppLog.As(LogTypes.Windows);

        string before = DescribeRuntimeBinding();

        _authService.ReloadConfig();
        SeedDeployHeaderFromLastResult();

        InitializeDeploySteps();
        InitializeFoundryDeployments();
        InitializeSendEvent();
        InitializeLogStore();
        InitializeTranscriptStore();
        InitializeKustoStore();
        InitializeEnrichClient();
        InitializeProcessClient();
        InitializeTranscribeClient();
        StartPrepareConversation();
        RefreshDeploy();
        SeedRowsFromKnownValues();

        string after = DescribeRuntimeBinding();
        // Says whether the process moved to the deployment just completed or is still bound to an old one.
        if (string.Equals(before, after, StringComparison.Ordinal))
            _log.Info($"Runtime reconnected; still running against {after}.");
        else
            _log.Info($"Runtime reconnected; switched from {before} to {after}.");

        ReportRuntimeBinding(after);

        // A view that found no store while startup was still reading the deployment is read again now the stores are rebuilt.
        _ = RefreshViewsWaitingOnDataExplorerAsync();
    }

    private bool _runtimeReconnectPending;

    // What this process is actually talking to, in one line.
    private string DescribeRuntimeBinding()
    {
        var account = ResolveFoundryAccountName();

        return string.IsNullOrWhiteSpace(account.Value)
            ? "no Foundry account (source: none)"
            : $"{account.Value} (source: {account.Source})";
    }

    // Says when the process is pinned to an account other than the permanent one, for example by an override or environment variable.
    // Compared against the permanent name, not a run identifier, because accounts carry no timestamp.
    private void ReportRuntimeBinding(string binding)
    {
        string expected = BuildDeployContext().FoundryAccountName;

        if (expected.Length == 0 || binding.Contains(expected, StringComparison.OrdinalIgnoreCase))
            return;

        string warning =
            $"This process is running against {binding}, which is not the permanent Foundry account {expected}. " +
            "Memory will use the older one until that is resolved.";

        _log.Error(warning);
        ShowDeployBanner(warning, "Clear any Deploy page override for the Foundry account, or restart the app to pick up the current deployment.");
    }

    // Resolves Foundry's runtime config only; the Deploy page reads the host and project set here.
    private void InitializeFoundryDeployments()
    {
        ClearModelDeploymentProblem();
        _foundryDeploymentNames.Clear();

        try
        {
            var config = ResolveFoundryRuntimeConfig();
            _foundryHost = config.Host;
            _foundryProject = config.ProjectName;
            _foundryHostSource = config.HostSource;
            _foundryProjectSource = config.ProjectSource;

            // The deployments the app creates, listed on the Deploy page and disjoint from the picker's models.
            var deployments = ReadFoundryModelSpecs()
                .Select(spec => spec.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (string deployment in deployments)
                _foundryDeploymentNames.Add(deployment);
        }
        catch (Exception ex)
        {
            _log.Error($"Failed to read Foundry model deployments from appsettings.json. {ex}");
        }

        // The dropdowns are filled unconditionally from a declared list, so they need no guard for discovery or credentials.
        _ = LoadModelRowsAsync();

        foreach (string call in ModelCalls.All)
            BoxFor(call).IsEnabled = true;

        // THE SEAT, AFTER THE CONFIG IT NEEDS. It is not the answering seat and the dropdowns above
        // do not choose it; it is the desktop's memory helpers', on fnGenerate.
        ConnectMemoryHelperProvider();
    }

    // A value the user typed into a Deploy page field. Kept apart from the values a deployment
    // captured so an edit outranks them, and so the next deployment can clear the edit it replaces.
    private string? GetOverride(string key)
    {
        var overrides = _authService.LocalConfig?.Overrides;
        if (overrides == null)
            return null;

        foreach (var pair in overrides)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
                return pair.Value;
        }

        return null;
    }

    // Resolution runs newest-wins, so a value from an earlier deployment never outlives the one that replaced it.
    // The one place the Foundry account is resolved, so everything that reads it agrees on a host.
    private (string? Value, string Source) ResolveFoundryAccountName()
    {
        var deployed = LoadLatestDeployResult();
        string statePath = DeployState.FindPath(DeployState.FileName) ?? "(nothing deployed from this machine)";

        return ResolveWithSource(
            ("MAAS_FOUNDRY_ACCOUNT_NAME environment variable", Environment.GetEnvironmentVariable("MAAS_FOUNDRY_ACCOUNT_NAME")),
            ("Deploy page override", GetOverride("foundryAccountName")),
            ($"recorded foundryAccountName ({statePath})", GetDeployedValue(deployed, "foundryAccountName")),

            // The permanent name, composed the way the deploy composes it; a timestamped fallback would resolve to a host that does not answer.
            ("the permanent naming convention", BuildDeployContext().FoundryAccountName));
    }

    private FoundryRuntimeConfig ResolveFoundryRuntimeConfig()
    {
        var localConfig = _authService.LocalConfig;
        var settings = _authService.AppSettings;
        var deployed = LoadLatestDeployResult();
        string statePath = DeployState.FindPath(DeployState.FileName) ?? "(nothing deployed from this machine)";

        var accountNameResolution = ResolveFoundryAccountName();
        string? accountName = accountNameResolution.Value;

        var projectResolution = ResolveWithSource(
            ("MAAS_FOUNDRY_PROJECT environment variable", Environment.GetEnvironmentVariable("MAAS_FOUNDRY_PROJECT")),
            ("Deploy page override", GetOverride("foundryProjectName")),
            ($"recorded foundryProjectName ({statePath})", GetDeployedValue(deployed, "foundryProjectName")),
            ("appsettings.json foundryProjectName", settings.FoundryProjectName),
            ("DefaultFoundryProject constant", DefaultFoundryProject));

        string projectName = projectResolution.Value!;

        var hostResolution = ResolveWithSource(
            ("MAAS_FOUNDRY_HOST environment variable", Environment.GetEnvironmentVariable("MAAS_FOUNDRY_HOST")),
            ("Deploy page override", GetOverride("foundryHost")),
            ($"derived from account name via {accountNameResolution.Source}", string.IsNullOrWhiteSpace(accountName) ? null : $"https://{accountName}.services.ai.azure.com"),
            ("recorded foundryHost", localConfig?.FoundryHost),
            ("DefaultFoundryHost constant", DefaultFoundryHost));

        string host = hostResolution.Value!;

        _log.Info(
            $"Foundry runtime config resolved: host={host} (source: {hostResolution.Source}); " +
            $"project/workspace={projectName} (source: {projectResolution.Source}); " +
            $"account={accountName ?? "(none)"} (source: {accountNameResolution.Source})");

        return new FoundryRuntimeConfig(host.TrimEnd('/'), projectName, hostResolution.Source, projectResolution.Source);
    }

    // Returns the first non-empty candidate together with a label describing where it came from.
    private static (string? Value, string Source) ResolveWithSource(params (string Source, string? Value)[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate.Value))
                return (candidate.Value, candidate.Source);
        }

        return (null, "unresolved");
    }

    // The desktop memory helpers share fnGenerate; this runs after either dependency may have arrived second.
    // See eve-documentation/DECISIONS.md#decision-the-foundry-account-holds-no-text-model.
    private void ConnectMemoryHelperProvider()
    {
        if (_generateClient is null)
            return;

        // The memory helpers have no seat, so they run the catalog's default family's newest model, resolved as they are seated.
        string model = DeployManifest.Catalog().DefaultModel;

        var provider = new GenerateTextCompleter(
            _generateClient, model, CostCallers.Extraction, _log);

        UseProvider(provider, model, resetConversation: false);

        _log.Info(
            $"Memory helpers seated: provider={provider.GetType().Name} targetUri={provider.TargetUri} model={provider.ModelId}",
            LogTypes.Process);
    }

    // One caller and one seat: only the memory helpers use it, and they want a completer.
    private void UseProvider<TProvider>(TProvider provider, string modelLabel, bool resetConversation)
        where TProvider : IAiProvider, ITextCompleter
    {
        if (resetConversation)
        {
            // Switching model also starts a new conversation, so the turns after the switch are grouped apart from those before it.
            _conversationId = Guid.NewGuid().ToString("N");
            ReportFooterResult($"Switched model to {modelLabel}. Conversation reset.");
            UpdateSessionDisplay();
            _log.Info($"New conversation started: {_conversationId}");
            StartPrepareConversation();
        }

        RefreshDeploy();
    }

    // The five per-call SelectionChanged handlers live in MainWindow.ModelSelector.cs, where they
    // ask the declared list rather than assuming the selected item is a Foundry deployment name.

    private void ClearModelDeploymentProblem()
    {
    }

    private void InitializeSendEvent()
    {
        string eventHubName = ResolveEventHubName();
        string fullyQualifiedNamespace = ResolveEventHubNamespace();

        if (_authService.Credential is null)
        {
            ReportLogSinkUnavailable("not signed in, so nothing is being captured");
            return;
        }

        if (string.IsNullOrWhiteSpace(fullyQualifiedNamespace) || string.IsNullOrWhiteSpace(eventHubName))
        {
            ReportLogSinkUnavailable("the Event Hub address could not be composed, because the deploy header is incomplete");
            return;
        }

        AttachSendEvent(fullyQualifiedNamespace, eventHubName);
    }

    // Shared by the recorded and the live-resolved paths: builds the writer and only claims success once it validates under the signed-in identity.
    private void AttachSendEvent(string fullyQualifiedNamespace, string eventHubName)
    {
        if (_authService.Credential is not { } credential)
        {
            ReportLogSinkUnavailable("not signed in, so nothing is being captured");
            return;
        }

        SendEvent writer;
        try
        {
            // You, the identity already reading Data Explorer. No key is held anywhere.
            writer = new SendEvent(credential, fullyQualifiedNamespace, eventHubName);
        }
        catch (Exception ex)
        {
            ReportLogSinkUnavailable($"Event Hub capture could not be created: {ex.Message}");
            return;
        }

        // Only claim success once the namespace and entity actually resolve under this identity.
        _ = ConnectSendEventAsync(writer);
    }


    private const int EventHubSignInAttempts = 5;
    private static readonly TimeSpan EventHubSignInRetryDelay = TimeSpan.FromSeconds(15);

    private async Task ConnectSendEventAsync(SendEvent writer)
    {
        string target = $"namespace={writer.FullyQualifiedNamespace} eventHub={writer.EventHubName}";

        // A refused sign-in, a name the network cannot resolve for a moment or a dropped connection is asked again before capture is given up:
        // a new secret takes a minute to reach all of Entra, and one lost lookup on this PC once stopped capture until the app restarted.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await writer.ConnectAsync();
                break;
            }
            catch (Exception ex) when (attempt < EventHubSignInAttempts && EventHubConnectRetry.Retries(ex))
            {
                await Task.Delay(EventHubSignInRetryDelay);
            }
            catch (Exception ex)
            {
                ReportLogSinkUnavailable($"Event Hub capture is unusable: {target}; {ex.Message}");
                await LogEventHubHostDiagnosticAsync(writer.FullyQualifiedNamespace);
                return;
            }
        }

        _sendEvent = writer;
        ClearLogSinkWarning();
        NoteStoreReady("Event Hub capture", target);

        // Narration goes down the same wire from here on, attached only once the namespace and entity resolved, because a sink over an unusable producer would hold the whole buffer.
        // StreamTo replaces rather than adds, and entries leave the pending queue only once accepted, so earlier lines are replayed rather than lost.
        _log.StreamTo(new EventHubAppLogSink(writer, () => _conversationId ?? string.Empty));

        // ONE ROW PER LAUNCH, so a healthy start is visible on the Logs tab instead of looking identical
        // to a dead sink. Logged after StreamTo so it goes down the wire it is reporting on.
        if (!_startRowLogged)
        {
            _startRowLogged = true;
            _log.Info("MaaS started; logs are sent by identity", LogTypes.Start);
        }
    }

    // Set once the start row has been written, so a reconnect does not write a second one.
    private bool _startRowLogged;

    // Separates "the captured namespace does not exist" from "the namespace exists but
    // the token was rejected". Both surface as a 404 invalid-audience on send.
    private async Task LogEventHubHostDiagnosticAsync(string fullyQualifiedNamespace)
    {
        if (string.IsNullOrWhiteSpace(fullyQualifiedNamespace))
            return;

        try
        {
            var addresses = await System.Net.Dns.GetHostAddressesAsync(fullyQualifiedNamespace);
            _log.Error($"Event Hubs namespace {fullyQualifiedNamespace} resolves to {string.Join(", ", addresses.Select(address => address.ToString()))}; the host exists, so the failure is authorization or entity naming, not a stale namespace.");
        }
        catch (Exception ex)
        {
            _log.Error($"Event Hubs namespace {fullyQualifiedNamespace} does not resolve in DNS ({ex.Message}). No such namespace exists; check the Namespace setting on the Azure Event Hub row.");
        }
    }

    // Every Kusto read and write goes to the Azure Data Explorer database; its query URI comes from that step's capture.
    private string? GetKustoQueryUri()
        => GetOverride("dataExplorerQueryUri") ?? GetDeployedValue(LoadLatestDeployResult(), "dataExplorerQueryUri");

    // Managed Grafana's address, as the Dashboards row recorded it.
    private string? GetGrafanaEndpoint()
        => GetOverride(GrafanaPanelAddress.EndpointKey) ?? GetDeployedValue(LoadLatestDeployResult(), GrafanaPanelAddress.EndpointKey);

    private string GetKustoDatabase()
        => GetOverride("dataExplorerDatabase")
            ?? GetDeployedValue(LoadLatestDeployResult(), "dataExplorerDatabase")
            ?? DeployAzureDataExplorer.DatabaseName(BuildDeployContext());

    private void InitializeLogStore()
    {
        string? queryUri = GetKustoQueryUri();
        string databaseName = GetKustoDatabase();
        string tableName = LogQuery.ResolveTableName();

        // The recorded table name is not consulted: a table name is declared by the schema, not discovered by a deployment. See LogQuery.ResolveTableName.
        // See eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.

        if (string.IsNullOrWhiteSpace(queryUri) || string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(tableName))
        {
            _log.Error("Kusto log queries are not configured; the Logs tab will show the local buffer only. Run the Azure Data Explorer step to capture dataExplorerQueryUri.");
            return;
        }

        // Reads happen as the application registration, so there is nothing to query until it exists.
        if (_authService.Credential is null)
        {
            _log.Error("Data Explorer log queries need the application registration; the Logs tab will show the local buffer only. Deploy the Azure Application Registration step.");
            return;
        }

        _logStore = new DataExplorerLogStore(queryUri, databaseName, tableName, _authService.Credential);
        NoteStoreReady("Data Explorer log queries", $"dataExplorer={queryUri} database={databaseName} table={tableName}");

        // Built from the same two settings rather than its own, because there is one database and a
        // second pair of names would be a second place the answer lives.
        _analysisStore = new AnalyzeStore(queryUri, databaseName, _authService.Credential);
    }

    private void InitializeTranscriptStore()
    {
        var config = _authService.LocalConfig;
        string? queryUri = GetKustoQueryUri();
        string databaseName = GetKustoDatabase();
        string tableName = Environment.GetEnvironmentVariable("MAAS_DATA_EXPLORER_TRANSCRIPTS_TABLE") ?? config?.DataExplorerTranscriptsTable ?? EveTables.Transcripts;

        if (string.IsNullOrWhiteSpace(queryUri) || string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(tableName))
        {
            _log.Error("Kusto transcript history is not configured; recall and the Transcripts tab are disabled. Run the Azure Data Explorer step to capture dataExplorerQueryUri.");
            return;
        }

        if (_authService.Credential is null)
        {
            _log.Error("Data Explorer transcript history needs the application registration; recall and the Transcripts tab are disabled. Deploy the Azure Application Registration step.");
            return;
        }

        _transcriptStore = new TranscriptStore(queryUri, databaseName, tableName, _authService.Credential);
        NoteStoreReady("Data Explorer transcript history", $"dataExplorer={queryUri} database={databaseName} table={tableName}");
    }

    // The enrich call's route out of this process, rebuilt on every reconnect; it addresses Enrich, so retrieval lives on the far side of it.
    // The application registration signs in, because the function app admits only the applications on its allow-list. See eve-documentation/DECISIONS.md#decision-retrieval-belongs-to-enrich-not-to-any-client.
    private void InitializeEnrichClient()
    {
        _enrichClient = null;

        string? invokeUri =
            Environment.GetEnvironmentVariable("MAAS_FUNCTION_ENRICH_URI")
            ?? GetOverride("enrichUri")
            ?? GetDeployedEnrichUri();

        // No compiled default: a host in source addresses the wrong app after a rename, and the 404 reads like a permissions problem.
        if (string.IsNullOrWhiteSpace(invokeUri))
        {
            _log.Error(
                "Enrichment is not configured: no callHandlerHost or callHandlerName was recorded or found live, " +
                "so the function app's Enrich route is unknown. Deploy the Call Handler step. Turns will record no interpretation.");
            return;
        }

        // An explicit off switch: with no fallback behind it, the turn enriches nothing, which makes no enrichment reachable deliberately for diagnosis.
        if (string.Equals(invokeUri, "off", StringComparison.OrdinalIgnoreCase))
        {
            _log.Info("Enrichment is switched off; turns will record no interpretation.");
            return;
        }

        var tokenProvider = CreateFunctionAppTokenProvider();

        if (tokenProvider is null)
        {
            _log.Error("Enrichment needs you signed in and the application registration recorded; turns will record no interpretation. Sign in, and deploy the Azure Application Registration step.");
            return;
        }

        _enrichClient = EnrichClient.Create(invokeUri, tokenProvider, log: _log);

        // No model in this line: the model is declared inside Enrich and reported per call, so it is named only after a turn has run.
        _log.Info(
            $"Enrichment initialized: it calls the Enrich function at {invokeUri}; " +
            "the model, the instruction, the graph query and the enrichment are all inside that function");
    }

    // The function app's host, as the Call Handler step recorded it or composed from the app's name; null when neither is known.
    private string? GetDeployedFunctionAppHost()
    {
        var deployed = LoadLatestDeployResult();

        return FunctionAppRoutes.ResolveHost(
            GetDeployedValue(deployed, "callHandlerHost"),
            GetDeployedValue(deployed, "callHandlerName"));
    }

    // Your token for the function app, carrying your invoke role; cached because the clients ask on every send; null when nobody is signed in or no API is recorded.
    private Func<CancellationToken, Task<string>>? CreateFunctionAppTokenProvider()
    {
        if (_authService.Credential is null || string.IsNullOrWhiteSpace(_authService.ApiClientId))
            return null;

        var credential = maas.Azure.CachingTokenCredential.Wrap(_authService.Credential);
        string scope = FunctionAppRoutes.UserScope(_authService.ApiClientId);

        return async cancellationToken =>
        {
            var token = await credential.GetTokenAsync(
                new global::Azure.Core.TokenRequestContext([scope]),
                cancellationToken);

            return token.Token;
        };
    }

    // The enrich URI composed from the function app host, or null when the deployment recorded neither the host nor the app's name.
    private string? GetDeployedEnrichUri()
        => GetDeployedFunctionAppHost() is { } host ? EnrichClient.BuildFunctionAppInvokeUri(host) : null;

    // The process client for the two comparison arms. Not an error when missing, because nothing on the person's path calls it and the arm reports the failure in its own section.
    private void InitializeProcessClient()
    {
        _generateClient = null;

        string? invokeUri =
            Environment.GetEnvironmentVariable("MAAS_FUNCTION_PROCESS_URI")
            ?? GetOverride("processUri")
            ?? GetDeployedProcessUri();

        var tokenProvider = CreateFunctionAppTokenProvider();

        if (string.IsNullOrWhiteSpace(invokeUri) || tokenProvider is null)
        {
            _log.Info(
                "fnGenerate is not configured; the raw and transcript comparison arms will report that they could not run.",
                LogTypes.Process);
            return;
        }

        _generateClient = new GenerateClient(invokeUri, tokenProvider, log: _log);

        // The memory helpers run through this same client, so the seat is made the moment there is one to make it on.
        ConnectMemoryHelperProvider();
    }

    private string? GetDeployedProcessUri()
        => GetDeployedFunctionAppHost() is { } host ? GenerateClient.BuildFunctionAppInvokeUri(host) : null;

    // The record half of Deliver's route out of this process. This window does not send the turn's record
    // itself: the Transcribe function sends it to the records Event Hub.
    private void InitializeTranscribeClient()
    {
        _transcribeClient = null;

        string? invokeUri =
            Environment.GetEnvironmentVariable("MAAS_FUNCTION_TRANSCRIBE_URI")
            ?? GetOverride("transcribeUri")
            ?? GetDeployedTranscribeUri();

        if (string.IsNullOrWhiteSpace(invokeUri))
        {
            _log.Error(
                "Transcribe is not configured: no callHandlerHost or callHandlerName was recorded or found live, " +
                "so the function app's Transcribe route is unknown. Deploy the Call Handler step. Turns will not be recorded.");
            return;
        }

        var tokenProvider = CreateFunctionAppTokenProvider();

        if (tokenProvider is null)
        {
            _log.Error("Transcribe needs you signed in and the application registration recorded; turns will not be recorded. Sign in, and deploy the Azure Application Registration step.");
            return;
        }

        _transcribeClient = TranscribeClient.Create(invokeUri, tokenProvider);

        _log.Info($"Transcribe initialized: it calls the Transcribe function at {invokeUri}");
    }

    // send_event, which every channel records through; embed_turn embeds the turn off the hub before it lands.
    private string? GetDeployedTranscribeUri()
        => GetDeployedFunctionAppHost() is { } host ? TranscribeClient.BuildFunctionAppInvokeUri(host, TranscribeClient.SendFunctionName) : null;

    // One Kusto transport serves the Ant Trails Graph tab and the shared Logs and Costs stores.
    private void InitializeKustoStore()
    {
        string? queryUri = GetKustoQueryUri();
        string databaseName = GetKustoDatabase();

        // Cleared first: this runs on every reconnect, and returning early would write the next conversation's memory into the stack that was just replaced.
        _graphStore = null;

        if (string.IsNullOrWhiteSpace(queryUri) || string.IsNullOrWhiteSpace(databaseName))
        {
            _log.Error("Azure Data Explorer is not configured; graph reads and shared sinks are unavailable. Run the Azure Data Explorer step to capture dataExplorerQueryUri.");
            RebuildDataExplorerSinks();
            return;
        }

        if (_authService.Credential is null)
        {
            _log.Error("Data Explorer access needs the application registration. Deploy the Azure Application Registration step.");
            RebuildDataExplorerSinks();
            return;
        }

        _graphStore = new KustoStore(queryUri, databaseName, _authService.Credential, _log);
        NoteStoreReady("Data Explorer store", $"dataExplorer={queryUri} database={databaseName} graph={EveTables.NodeFirstAndLastSeen}, {EveTables.Edges}");
        RebuildDataExplorerSinks();
        // The header shows what the acting person's chats answer to as soon as it can be read.
        _ = ReadAssistantNameAsync();
    }

    // The stores hanging off the Kusto connection are rebuilt together whenever it changes.
    private void RebuildDataExplorerSinks()
    {
        // The costs sink, on the same connection: the Cost tab reads this table, so a stage's spend is written from the turn that made it.
        _costSink = _graphStore != null
            ? new DataExplorerCostSink(_graphStore, CostQuery.ResolveTableName())
            : null;

        // Narration goes to the direct Kusto sink, attached here because this is the first moment a credential and a query uri both exist; StreamTo replays earlier lines.
        // It is the fallback for the window before the Event Hub writer validates and when it is unconfigured; StreamTo holds one sink, so the two never run together.
        if (_graphStore != null)
        {
            _log.StreamTo(new DataExplorerAppLogSink(_graphStore, LogsTableName, () => _conversationId ?? string.Empty));
        }

    }

    // The same resolution InitializeTranscriptStore uses, in one place so the loop and the tab cannot
    // end up reading different tables.
    private string GetTranscriptsTableName()
        => Environment.GetEnvironmentVariable("MAAS_DATA_EXPLORER_TRANSCRIPTS_TABLE")
            ?? _authService.LocalConfig?.DataExplorerTranscriptsTable
            ?? "Transcripts";

    // The one table every pipeline writes to, named from EveTables. See eve-documentation/DECISIONS.md#decision-logs-is-one-table-typed-by-a-row-value.
    private const string LogsTableName = EveTables.Logs;

    private sealed record FoundryRuntimeConfig(string Host, string ProjectName, string HostSource, string ProjectSource);
}
