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

// What the Deploy tab knows about the stack: the last result file, the live read, local config values and the deploy context.
public sealed partial class MainWindow
{
    // Why the deployment state file could not be read, or null when it read cleanly or was simply
    // not there. Absence of a file is not a problem; a file that will not parse is.
    private string? _deployResultProblem;

    // The storage account the Storage Account step adopted, cached so the Call Handler step
    // below it reads this run's answer rather than a config snapshot taken at sign-in.
    private string? _declaredStorageAccountName;




    // The identifier of the run that wrote the state file, kept beside the two sections because it describes the run rather than being discovered.
    private string? _deployResultRunId;

    // What the most recent deploy recorded, merged with completed live reads of permanent resources when no file has recorded them.
    // See eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
    private IReadOnlyDictionary<string, string> LoadLatestDeployResult()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var snapshot = DeployState.Load();
        _deployResultRunId = snapshot.RunId;

        if (snapshot.Problem is { } problem)
            NoteDeployResultProblem(snapshot.Path ?? DeployState.FileName, problem);
        else
        {
            foreach (var pair in snapshot.Discovered)
                values[pair.Key] = pair.Value?.ToString() ?? string.Empty;

            _deployResultProblem = null;
        }

        foreach (var pair in _liveDeploymentValues.Values)
        {
            if (!values.ContainsKey(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                values[pair.Key] = pair.Value;
        }

        return values;
    }

    private Task<DeployLiveDiscovery.Read> ReadLiveDeploymentValuesAsync(CancellationToken cancellationToken)
    {
        var context = BuildDeployContext();
        var credential = GetCachedDeployUserCredential(context.TenantId);
        return credential is null
            ? Task.FromResult(new DeployLiveDiscovery.Read("No signed-in user credential is available for live deployment discovery. Confirm or run a Deploy row to sign in.", []))
            : DeployLiveDiscovery.ReadAsync(credential, context, cancellationToken);
    }

    private void StartLiveDeploymentRead(bool reconnectWhenDone)
    {
        if (_liveDeploymentValues.Values.Count > 0 && !_liveDeploymentValues.IsRefreshing)
            return;

        int activity = BeginFooterActivity("Reading live deployment values");
        bool started = _liveDeploymentValues.StartRefresh(
            status => _ = DispatcherQueue.TryEnqueue(() =>
            {
                string message = status;

                if (status.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                    status.Contains("not refreshed", StringComparison.OrdinalIgnoreCase) ||
                    status.Contains("warning", StringComparison.OrdinalIgnoreCase))
                    FailFooterActivity(activity, status);
                else if (status.Contains("values read", StringComparison.OrdinalIgnoreCase))
                    CompleteFooterActivity(activity);
                else
                    UpdateFooterActivity(activity, message);
            }),
            completedValues =>
            {
                if (reconnectWhenDone)
                    _liveReadReconnectPending = true;

                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (reconnectWhenDone)
                        ReconnectRuntime();
                });
            });

        if (!started)
            CompleteFooterActivity(activity);
    }

    // The read that follows says "Reading live deployment values." on the footer, so clearing says nothing of its own.
    private void ClearLiveDeploymentRead() => _liveDeploymentValues.Clear();

    // Said once per distinct problem, because this is called on every probe, tab load and settings refresh.
    private void NoteDeployResultProblem(string path, string reason)
    {
        string problem = $"{path} could not be read ({reason})";

        if (string.Equals(_deployResultProblem, problem, StringComparison.Ordinal))
            return;

        _deployResultProblem = problem;

        _log.Error(
            "The deploy result file exists but could not be read, so values are resolving from appsettings.json instead. " +
            "That file is not rewritten by a deployment, so it can name a resource that has since been replaced. " +
            problem);
    }

    private static string? GetDeployedValue(IReadOnlyDictionary<string, string> deployed, string key)
        => deployed.TryGetValue(key, out string? value) ? value : null;

    // The Event Hub's address is ours to choose, so it is composed from the deploy header rather than discovered.
    private string ResolveEventHubName()
        => GetOverride("eventHubName") ?? DeployAzureEventHub.EventHubName;

    private string ResolveEventHubNamespace()
    {
        try
        {
            return GetOverride("eventHubNamespace") ?? DeployAzureEventHub.FullyQualifiedNamespace(BuildDeployContext());
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    // A committed setting is written as an override so it outranks the captured value without erasing it.
    // Applying is queued because this is called from a binding, and reconnecting rebuilds the collection that binding belongs to.
    private void CommitSetting(string key, string description, string value)
    {
        // Discarded rather than returned: this is a person typing in a field, so there is no step
        // to fail and UpdateLocalConfig has already logged anything that went wrong.
        _ = UpdateLocalConfig($"{description} override", node =>
        {
            if (node["overrides"] is not JsonObject overrides)
            {
                overrides = new JsonObject();
                node["overrides"] = overrides;
            }

            if (string.IsNullOrWhiteSpace(value))
                overrides.Remove(key);
            else
                overrides[key] = value;
        });

        _ = DispatcherQueue.TryEnqueue(ReconnectRuntime);
    }

    // A deployment replaces what the user typed for the values it just produced, which is what makes
    // Deploy All repopulate the fields rather than losing to a stale edit.
    private static void ClearOverrides(JsonObject node, params string[] keys)
    {
        if (node["overrides"] is not JsonObject overrides)
            return;

        foreach (string key in keys)
            overrides.Remove(key);
    }

    // The client id names the API the desktop asks your token for; it is not a credential. Any stored secret is removed, because nothing signs in with one.
    private void SaveApplicationRegistration(ApplicationRegistration registration)
    {
        SaveLocalSetting("AZURE_TENANT_ID", registration.TenantId);
        SaveLocalSetting(AzureAuthService.FunctionAppClientIdVariable, registration.ClientId);

        if (RemoveLocalSetting("AZURE_CLIENT_ID"))
            _log.Info($"AZURE_CLIENT_ID was removed from this Windows user profile; the client id is kept as {AzureAuthService.FunctionAppClientIdVariable}, so Azure.Identity no longer reads it as an identity to sign in as.");

        if (RemoveLocalSetting("AZURE_CLIENT_SECRET"))
            _log.Info("The application registration's client secret was removed from this Windows user profile; the desktop now calls everything as you.");

        _log.Info($"Application registration {registration.DisplayName} recorded; the desktop asks your sign-in for {FunctionAppRoutes.UserScope(registration.ClientId)}");

        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await _authService.AuthenticateAsync(status => _log.Info(status), allowInteractive: true);
                InitializeLogStore();
                InitializeTranscriptStore();
                InitializeKustoStore();
                InitializeEnrichClient();
                InitializeProcessClient();
                InitializeTranscribeClient();
                StartPrepareConversation();
                ClearLiveDeploymentRead();
                StartLiveDeploymentRead(reconnectWhenDone: true);
                _log.Info("Reconnected with the application registration's API recorded");
            }
            catch (Exception ex)
            {
                _log.Error("Failed to reconnect after recording the application registration: " + ex.Message);
            }
        });
    }

    // Captured connections and endpoints land in the gitignored deployment state file, never anywhere they could be committed.
    // Callers set keys on a flat object and DeployState routes each to its section. Returns null when the write landed, otherwise why not; deploy steps fail on non-null, UI callers discard it because it is already logged.
    private string? UpdateLocalConfig(string description, Action<JsonObject> apply)
    {
        if (DeployState.Update(apply, out string failure))
        {
            _log.Info($"{description} written to {DeployState.FindPath(DeployState.FileName) ?? DeployState.ResolveWritePath()}");
            return null;
        }

        string problem = $"Failed to write the {description} to the deployment state file: {failure}";
        _log.Error(problem);
        return problem;
    }

    // A new Foundry account means a new host, and model calls resolve from it, so a stale one points them at nothing.
    private string? SaveFoundryConnection(FoundryConnection connection)
        => UpdateLocalConfig("Foundry connection", node =>
        {
            node["foundryHost"] = connection.Host;
            node["foundryAccountName"] = connection.AccountName;
            node["foundryAccountId"] = connection.AccountId;
            node["foundryProjectName"] = connection.ProjectName;
            ClearOverrides(node, "foundryHost", "foundryAccountName", "foundryProjectName");
        });

    // The storage account a person created and this deployment adopts; it cannot be recovered from Azure and is held in memory first for the Call Handler step.
    private string? SaveDeclaredStorageAccountName(string name)
    {
        _declaredStorageAccountName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();

        return UpdateLocalConfig("storage account name", node =>
        {
            node["storageAccountName"] = name;
            ClearOverrides(node, "storageAccountName");
        });
    }

    // The portal's list of containers in the storage account the function app keeps its downloads in, or null before a deploy names it.
    private Uri? StorageContainersAddress()
    {
        try
        {
            var context = BuildDeployContext();
            return AzurePortalLinks.StorageContainers(context.TenantId, context.SubscriptionId, context.PermanentResourceGroupName, GetDeclaredStorageAccountName());
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    // The web interface the gateway serves, its address built when pressed, since the deploy settings are not yet read when the header is drawn.
    private async void WebInterfaceLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri(WebInterface.Url(BuildDeployContext())));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or UriFormatException)
        {
            ToolTipService.SetToolTip(WebInterfaceLink, $"Web Interface: {exception.Message}");
        }
    }

    private string? GetDeclaredStorageAccountName()
    {
        if (!string.IsNullOrWhiteSpace(_declaredStorageAccountName))
            return _declaredStorageAccountName;

        string? name = _authService.LocalConfig?.StorageAccountName;
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    // Persisted rather than held, because nothing later in the same Deploy All reads it back.
    private string? SaveCallHandlerConnection(CallHandlerConnection connection)
        => UpdateLocalConfig("call handler connection", node =>
        {
            node["callHandlerName"] = connection.SiteName;
            node["callHandlerId"] = connection.SiteId;

            // The host every function client composes its route from, as the site reported it.
            if (!string.IsNullOrWhiteSpace(connection.Host))
                node["callHandlerHost"] = connection.Host;

            ClearOverrides(node, "callHandlerName", "callHandlerHost");
        });

    // The object id of the signed-in person, whom the desktop calls everything as and the You role assignments grant to.
    private string? GetSignedInObjectId() => _authService.SignedInObjectId;

    // The interactively signed-in person, because the manifest declares settings whose expected value is that person.
    private string? GetDeployAdministrator()
        => FirstNonEmpty(
            _authService.FoundrySignedInUser,
            _authService.LocalConfig?.AppUserId);

    private IReadOnlyList<FoundryModelSpec> ReadFoundryModelSpecs()
    {
        var configured = _authService.AppSettings.FoundryModelDeployments ?? [];

        return configured
            .Where(model =>
                !string.IsNullOrWhiteSpace(model.Name) &&
                !string.IsNullOrWhiteSpace(model.ModelFormat) &&
                !string.IsNullOrWhiteSpace(model.ModelName))
            .Select(model => new FoundryModelSpec(
                model.Name!.Trim(),
                model.ModelFormat!.Trim(),
                model.ModelName!.Trim(),
                model.ModelVersion?.Trim(),
                string.IsNullOrWhiteSpace(model.SkuName) ? "GlobalStandard" : model.SkuName.Trim(),
                model.Capacity ?? 100))
            .ToArray();
    }

    // Azure and Graph probes must use a user credential; only an explicit Confirm or Deploy action may open the browser.
    private TokenCredential GetDeployCredential(string tenantId)
        => DeploymentUserCredentialPolicy.RequireUserCredential<TokenCredential>(
            () => GetCachedDeployUserCredential(tenantId),
            NoCredentialMessage);

    private TokenCredential? GetCachedDeployUserCredential(string tenantId)
        => _authService.TryGetSilentUserCredential(tenantId);

    private Task<TokenCredential> GetDeploymentUserCredentialAsync(DeployContext context, CancellationToken cancellationToken)
        => DeploymentUserCredentialPolicy.GetForActionAsync<TokenCredential>(
            token => _authService.GetInteractiveCredentialAsync(context.TenantId, token),
            cancellationToken);

    // Two conditions, two sentences, so the actionable case reads differently from the unactionable one.
    private const string NoCredentialMessage =
        "No signed-in user credential is available, so this Azure or Microsoft Graph check could not run.";

    // The header is seeded from the last deploy result so a step can resume that deployment. The field is the source of truth and the box is the editor,
    // because a context built from a control can only be built on the UI thread.
    private void SeedDeployHeaderFromLastResult()
    {
        var deployed = LoadLatestDeployResult();

        // Read from the files rather than the sign-in's view, which is empty until someone signs in, so the header never starts on the last deployment's values.
        var declared = maas.Deploy.DeclaredSettings.LoadLayered(maas.Deploy.DeclaredSettings.FindPath()).Root;

        // The declared tenant leads, as the subscription does below, so a move to a new tenant is not sent back to the last deployment's.
        _deployTenantId = FirstNonEmpty(
            _deployTenantId,
            maas.Deploy.DeclaredSettings.Text(declared, "foundryTenantId"),
            maas.Deploy.DeclaredSettings.Text(declared, "tenantId"),
            GetDeployedValue(deployed, "foundryTenantId"),
            _authService.TenantId);

        // The run identifier the app is running on, so a row can say a held value came from an
        // earlier deployment. Read as a field beside the sections rather than as a key inside one.
        _deployTimestamp = FirstNonEmpty(
            _deployTimestamp,
            _deployResultRunId);

        // The declared subscription leads, then the deploy result: the subscription is the choice a deployment was made under, not something it discovered.
        // ExtractSubscriptionId stays last as the migration path for configs written before the key existed.
        _deploySubscriptionId = FirstNonEmpty(
            _deploySubscriptionId,
            maas.Deploy.DeclaredSettings.Text(declared, "subscriptionId"),
            GetDeployedValue(deployed, "subscriptionId"),
            ExtractSubscriptionId(GetDeployedValue(deployed, "foundryAccountId")),
            ExtractSubscriptionId(_authService.LocalConfig?.FoundryAccountId));

    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return string.Empty;
    }

    // Resource IDs are the only place older deploy results carry the subscription.
    private static string? ExtractSubscriptionId(string? resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
            return null;

        const string marker = "/subscriptions/";
        int start = resourceId.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;

        start += marker.Length;
        int end = resourceId.IndexOf('/', start);
        return end < 0 ? resourceId[start..] : resourceId[start..end];
    }

    private static string GenerateDeployTimestamp()
        => GenerateTimestamp.Generate();

    // Composed by DeployContextBuilder, which also decides what an omitted prefix means, so a step run
    // from the command line targets the deployment this tab would target.
    private DeployContext BuildDeployContext()
    {
        var settings = _authService.AppSettings;

        var naming = new DeployNaming(
            settings.AzureRegion,
            settings.AppRegistrationPrefix,
            settings.FoundryAccountPrefix,
            settings.FoundryProjectName,
            settings.PermanentPrefix);

        return DeployContextBuilder.Compose(
            _deployTenantId,
            _deploySubscriptionId,
            DeployTimestamp,
            naming,

            // The signed-in person, from the same method every caller uses, so the probe and the deploy
            // cannot disagree about who that is.
            GetDeployAdministrator(),

            // The storage account a person created. Read the same way, so the probe addresses the
            // account the deploy will use rather than one composed from a prefix.
            GetDeclaredStorageAccountName(),

            // The builder reads the same Configure store the tab writes, so deploy cannot use a shadow copy.
            ConfigureSettings) with { ApproveDataLossAsync = ApproveDataLossAsync };
    }

    // A step that would discard data asks here first, on the window's thread, whatever thread the step runs on.
    private Task<bool> ApproveDataLossAsync(string title, string detail)
    {
        var answer = new TaskCompletionSource<bool>();
        bool queued = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
                {
                    Title = title,
                    Content = new Microsoft.UI.Xaml.Controls.TextBlock { Text = detail, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, IsTextSelectionEnabled = true },
                    PrimaryButtonText = "Discard and continue",
                    CloseButtonText = "Stop",
                    DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
                    XamlRoot = (Content as Microsoft.UI.Xaml.FrameworkElement)?.XamlRoot
                };
                answer.TrySetResult(await dialog.ShowAsync() == Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary);
            }
            catch (Exception exception)
            {
                _log.Warn($"The data-loss question could not be shown, so nothing was discarded: {exception.Message}");
                answer.TrySetResult(false);
            }
        });
        if (!queued)
            answer.TrySetResult(false);
        return answer.Task;
    }
}
