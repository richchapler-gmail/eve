using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;
using Azure.ResourceManager.Resources;
using maas.Diagnostics;


namespace maas.Deploy;

// Publishes eve-functions into the Function App the previous step created; a separate step because provisioning and publishing fail for unrelated reasons.
// It builds from source so the deployed handler always matches the repo, since a carried package would drift silently.
public sealed class DeployAzureCallHandlerCode : IDeployStep
{
    // Must match a [Function] name in eve-functions; Prepare is the one every turn starts with, so its absence means nothing was indexed.
    private const string FunctionName = "PrepareConversation";

    private const string SolutionFileName = "eve.slnx";
    private const string ProjectDirectoryName = "eve-functions";
    private const string ProjectFileName = "eve-functions.csproj";

    private const string SiteApiVersion = "2023-12-01";

    // The SCM site takes the ARM bearer token, so there is no publishing profile or stored password; a zip push gets a longer timeout than ARM steps.
    private static readonly TimeSpan PublishClientTimeout = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DeploymentTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FunctionVisibleTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAzureCallHandlerCode(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => "azure-call-handler-code";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            string group = context.PermanentResourceGroupName;

            var resourceGroupRead = await DeployProbe.ReadAsync(
                () => subscription.GetResourceGroupAsync(group, cancellationToken),
                $"GET resourceGroups/{group}",
                $"resource group {group}",
                "deploy the permanent resource group step; the Function App is created inside it");

            if (!resourceGroupRead.Found)
                return resourceGroupRead.Unread!;

            var site = await DeployProbe.ReadAsync(
                () => resourceGroupRead.Value!.GetWebSites().GetAsync(context.CallHandlerName, cancellationToken),
                $"GET {group}/sites/{context.CallHandlerName}",
                $"Function App {context.CallHandlerName}",
                "deploy the Call Handler step; this step publishes into that app");

            if (!site.Found)
                return site.Unread!;

            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), PublishClientTimeout, cancellationToken);

            return await ReadFunctionAsync(http, context.CallHandlerName, site.Value!.Id.ToString(), cancellationToken);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string siteName = context.CallHandlerName;
        string? stagingDirectory = null;

        try
        {
            if (!TryLocateProject(out string projectFile, out string locateFailure))
            {
                log.Error(locateFailure);
                return DeployStepResult.Failed("eve-functions source not found");
            }

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);
            var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);

            if (!await resourceGroup.Value.GetWebSites().ExistsAsync(siteName, cancellationToken))
            {
                string missing = $"Function App {siteName} does not exist, so there is nothing to publish into. Run the Call Handler step first.";
                log.Error(missing);
                return DeployStepResult.Failed($"No Function App {siteName}");
            }

            var site = await resourceGroup.Value.GetWebSiteAsync(siteName, cancellationToken);

            string? scmHost = ReadScmHost(site.Value);

            if (string.IsNullOrWhiteSpace(scmHost))
            {
                log.Error($"Function App {siteName} reports no SCM host name, so there is no endpoint to publish to. Re-run this step once it finishes provisioning.");
                return DeployStepResult.Failed("No SCM host");
            }

            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), PublishClientTimeout, cancellationToken);

            // Ask what is already deployed before building anything, of the source rather than the package, which is not reproducible.
            // The linked eve-interface sources are hashed too, since the functions compile them; Flex discards the deployment message: eve-documentation/DECISIONS.md#decision-one-source-fingerprint-decides-whether-a-step-rebuilds.
            string fingerprint = SourceFingerprint.ShortOfProject(projectFile, SourceFingerprint.BuildOutputDirectories);

            log.Detail($"The call handler source, with the {SourceFingerprint.LinkedCompileFiles(projectFile).Count:N0} eve-interface file(s) it links, hashes to {fingerprint}.");

            string? recorded = await ReadRecordedFingerprintAsync(site.Value, log, cancellationToken);

            if (Matches(recorded, fingerprint))
            {
                log.Success($"{siteName} is already running this source; not rebuilding or republishing.");

                return DeployStepResult.Ok(
                    FunctionName,
                    new Dictionary<string, string>
                    {
                        ["Function App"] = siteName,
                        ["Function"] = FunctionName,
                        ["Source"] = projectFile,
                        ["Package"] = "unchanged",
                        ["Method"] = $"not republished; {FingerprintSettingName} on the app already reads {fingerprint}"
                    });
            }

            log.Detail(recorded == null
                ? $"{siteName} records no source fingerprint, so this publishes."
                : $"{siteName} records {recorded}, which is not this source, so this publishes.");

            stagingDirectory = Path.Combine(Path.GetTempPath(), "eve-functions-publish-" + Guid.NewGuid().ToString("n"));
            string publishDirectory = Path.Combine(stagingDirectory, "publish");
            string packagePath = Path.Combine(stagingDirectory, "eve-functions.zip");

            if (!await TryBuildAsync(projectFile, publishDirectory, log, cancellationToken))
                return DeployStepResult.Failed("dotnet publish failed");

            log.Step("Packaging the published output");
            ZipFile.CreateFromDirectory(publishDirectory, packagePath, CompressionLevel.Optimal, includeBaseDirectory: false);
            long packageBytes = new FileInfo(packagePath).Length;
            log.Detail($"Package is {packageBytes / 1024:N0} KB.");

            if (!await DeployHostReadiness.WaitForHostAsync(
                    http,
                    $"https://{scmHost}/api/deployments/latest",
                    scmHost!,
                    DeployHostReadiness.DefaultCap,
                    DeployHostReadiness.DefaultInterval,
                    log,
                    cancellationToken))
            {
                log.Error($"{scmHost} still does not resolve after {DeployHostReadiness.DefaultCap.TotalMinutes:N0} minutes, so there is nowhere to publish to. The Function App exists; its host name has not appeared in DNS. Re-run this step.");
                return DeployStepResult.Failed($"{scmHost} did not resolve");
            }

            if (!await TryUploadAsync(http, scmHost!, packagePath, fingerprint, log, cancellationToken))
                return DeployStepResult.Failed("Publish was rejected");

            string? notVisible = await WaitForFunctionAsync(http, siteName, site.Value.Id.ToString(), log, cancellationToken);

            if (notVisible != null)
            {
                // The reason comes from the read rather than being composed here, so a refusal reads
                // as a refusal instead of as an indexing delay.
                log.Error(notVisible);
                return DeployStepResult.Failed(notVisible);
            }

            // Recorded last and only here: any earlier would let a failed run make the next run skip a publish that never landed.
            await RecordFingerprintAsync(site.Value, fingerprint, log, cancellationToken);

            log.Success($"{FunctionName} is live on {siteName}.");

            return DeployStepResult.Ok(
                FunctionName,
                new Dictionary<string, string>
                {
                    ["Function App"] = siteName,
                    ["Function"] = FunctionName,
                    ["Source"] = projectFile,
                    ["Package"] = $"{packageBytes / 1024:N0} KB",
                    ["Method"] = $"zip deploy, built locally; {FingerprintSettingName} recorded as {fingerprint}"
                });
        }
        catch (OperationCanceledException)
        {
            log.Error($"Publishing eve-functions to {siteName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Publishing eve-functions to {siteName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
        finally
        {
            TryDelete(stagingDirectory);
        }
    }

    // ---- source ---------------------------------------------------------------------------------

    // Published from the clone's source; with no clone found, saying so beats publishing an app with no functions.
    private static bool TryLocateProject(out string projectFile, out string failure)
    {
        projectFile = string.Empty;

        if (RepositoryFolder.FindUpward(SolutionFileName) is not { } root)
        {
            failure = $"No {SolutionFileName} was found above {RepositoryFolder.Searched()}, so the {ProjectDirectoryName} source cannot be located. This step publishes from the repository and needs the clone eve was built from.";
            return false;
        }

        string candidate = Path.Combine(root, ProjectDirectoryName, ProjectFileName);

        if (!File.Exists(candidate))
        {
            failure = $"{candidate} does not exist, so there is no call handler project to publish.";
            return false;
        }

        projectFile = candidate;
        failure = string.Empty;
        return true;
    }

    private static async Task<bool> TryBuildAsync(
        string projectFile,
        string publishDirectory,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        log.Step($"Building {Path.GetFileName(projectFile)}");

        Directory.CreateDirectory(publishDirectory);

        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("publish");
        startInfo.ArgumentList.Add(projectFile);
        startInfo.ArgumentList.Add("--configuration");
        startInfo.ArgumentList.Add("Release");
        startInfo.ArgumentList.Add("--output");
        startInfo.ArgumentList.Add(publishDirectory);

        // Terse output because a step log is not a build log. The tail is kept for the failure path,
        // which is the only case where the detail is worth reading.
        startInfo.ArgumentList.Add("--verbosity");
        startInfo.ArgumentList.Add("quiet");
        startInfo.ArgumentList.Add("--nologo");

        using var process = new Process { StartInfo = startInfo };

        var output = new StringBuilder();

        process.OutputDataReceived += (_, e) => AppendLine(output, e.Data);
        process.ErrorDataReceived += (_, e) => AppendLine(output, e.Data);

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            log.Error($"dotnet could not be started: {ex.Message}. The .NET SDK has to be on PATH for this step to build the call handler.");
            return false;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(BuildTimeout);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            log.Error($"dotnet publish did not finish within {BuildTimeout.TotalMinutes:N0} minutes and was stopped.");
            return false;
        }

        if (process.ExitCode == 0)
        {
            log.Detail($"Built into {publishDirectory}.");
            return true;
        }

        log.Error($"dotnet publish exited with code {process.ExitCode}.");

        foreach (string line in Tail(output.ToString(), 20))
            log.Detail(line);

        return false;
    }

    private static void AppendLine(StringBuilder builder, string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
            builder.AppendLine(line);
    }

    private static IEnumerable<string> Tail(string text, int lines)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .TakeLast(lines);

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // A build that will not die is not a reason to fail the step differently than it already has.
        }
    }

    private static void TryDelete(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return;

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // Temp files left behind are not worth failing a successful deployment over.
        }
    }

    // ---- what is already published ------------------------------------------------------------------

    // The application setting the source fingerprint is written into; owned by this step, not the Call Handler step, so the two cannot fight over the key.
    internal const string FingerprintSettingName = "MAAS_CALL_HANDLER_SOURCE";

    // True only when the app records exactly this source; any doubt republishes, since a rebuild costs less than an app quietly running old code.
    internal static bool Matches(string? recorded, string fingerprint)
        => !string.IsNullOrWhiteSpace(recorded) &&
           string.Equals(recorded, fingerprint, StringComparison.Ordinal);

    // A read that cannot answer is not a match, for the reason above.
    private static async Task<string?> ReadRecordedFingerprintAsync(
        WebSiteResource site,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        try
        {
            var settings = await site.GetApplicationSettingsAsync(cancellationToken);

            return settings.Value.Properties.TryGetValue(FingerprintSettingName, out string? recorded)
                ? recorded
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Detail($"The app's settings could not be read ({ex.Message}), so this publishes.");
            return null;
        }
    }

    // Read, set one key, write back, because UpdateApplicationSettings replaces the whole collection.
    // A failure here does not fail the step: the code is live, and the next run republishes and tries to record again.
    private static async Task RecordFingerprintAsync(
        WebSiteResource site,
        string fingerprint,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        try
        {
            var settings = await site.GetApplicationSettingsAsync(cancellationToken);

            if (settings.Value.Properties.TryGetValue(FingerprintSettingName, out string? current) &&
                string.Equals(current, fingerprint, StringComparison.Ordinal))
            {
                return;
            }

            settings.Value.Properties[FingerprintSettingName] = fingerprint;

            await site.UpdateApplicationSettingsAsync(settings.Value, cancellationToken);
            log.Detail($"{FingerprintSettingName} recorded as {fingerprint}, so the next run has something to compare against.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Detail(
                $"The published code is live but {FingerprintSettingName} could not be written ({ex.Message}). " +
                "The next run will republish rather than skip, which is the safe direction.");
        }
    }

    // ---- publishing -----------------------------------------------------------------------------

    private static async Task<bool> TryUploadAsync(
        HttpClient http,
        string scmHost,
        string packagePath,
        string fingerprint,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        // Flex Consumption deploys only through the SCM publish endpoint, with RemoteBuild=false because the package was built here.
        // The fingerprint goes in Deployer so the deployment history shows which source produced it; the endpoint discards `message`, and nothing reads Deployer back.
        string uri = $"https://{scmHost}/api/publish?RemoteBuild=false&Deployer={Uri.EscapeDataString("eve-" + fingerprint)}";
        string statusUri = $"https://{scmHost}/api/deployments/latest";

        log.Step($"Publishing to {scmHost}");

        using var stream = File.OpenRead(packagePath);
        using var content = new StreamContent(stream);

        // application/zip, not octet-stream: the endpoint answers 415 to anything else, which reads as a broken endpoint.
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");

        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            log.Error($"Another deployment to {scmHost} is already running. Wait for it to finish and run this step again.");
            return false;
        }

        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            log.Error($"The publish endpoint answered {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");
            return false;
        }

        // Flex Consumption answers 202 and finishes the work asynchronously, so a 202 on its own says
        // nothing about whether the code landed.
        return await WaitForDeploymentAsync(http, statusUri, log, cancellationToken);
    }

    private static async Task<bool> WaitForDeploymentAsync(
        HttpClient http,
        string statusUri,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + DeploymentTimeout;
        string reported = string.Empty;

        // Flex answers 202 while the package is applied and then briefly 404 once the record rolls over; that 404 is the end of a deployment, not a missing one.
        bool accepted = false;

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(PollInterval, cancellationToken);

            using var response = await http.GetAsync(statusUri, cancellationToken);

            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                accepted = true;
                continue;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                if (accepted)
                {
                    log.Detail("The deployment record rolled over, which Flex Consumption does when it finishes applying a package.");
                    return true;
                }

                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                string failureBody = await response.Content.ReadAsStringAsync(cancellationToken);
                log.Error($"Deployment status could not be read: {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(failureBody)}");
                return false;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            int? status = null;
            string statusText = string.Empty;

            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;

                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("status", out var statusElement) && statusElement.ValueKind == JsonValueKind.Number)
                        status = statusElement.GetInt32();

                    if (root.TryGetProperty("status_text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
                        statusText = textElement.GetString() ?? string.Empty;

                    if (statusText.Length == 0 && root.TryGetProperty("progress", out var progressElement) && progressElement.ValueKind == JsonValueKind.String)
                        statusText = progressElement.GetString() ?? string.Empty;
                }
            }
            catch (JsonException)
            {
                continue;
            }

            if (statusText.Length > 0 && !string.Equals(statusText, reported, StringComparison.Ordinal))
            {
                log.Detail(statusText);
                reported = statusText;
            }

            switch (status)
            {
                case 4:
                    log.Success("Package deployed.");
                    return true;

                case 3:
                    log.Error($"The deployment failed on the platform's side: {DeployArm.Trim(body)}");
                    return false;

                case -1:
                case 5:
                    log.Error("The deployment was cancelled on the platform's side, which usually means another deployment replaced it.");
                    return false;

                case 6:
                    log.Error($"The deployment was only partially applied, so the app is in an unknown state: {DeployArm.Trim(body)}");
                    return false;
            }
        }

        log.Error($"The deployment did not report success within {DeploymentTimeout.TotalMinutes:N0} minutes.");
        return false;
    }

    // ---- the deployed function --------------------------------------------------------------------

    // What ARM said about the function, kept apart: a refused read is not an absent function, and only absent is worth waiting on.
    // See eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
    private enum FunctionRead
    {
        Present,
        Absent,
        Refused,
        Failed
    }

    private static async Task<(FunctionRead State, string Detail)> ReadFunctionStateAsync(
        HttpClient http,
        string siteId,
        CancellationToken cancellationToken)
    {
        string uri = $"{DeployArm.BaseUri}{siteId}/functions/{FunctionName}?api-version={SiteApiVersion}";

        using var response = await http.GetAsync(uri, cancellationToken);

        if (response.IsSuccessStatusCode)
            return (FunctionRead.Present, $"{(int)response.StatusCode}");

        string body = DeployArm.Trim(await response.Content.ReadAsStringAsync(cancellationToken));
        string detail = $"{(int)response.StatusCode} {response.ReasonPhrase}: {body}";

        if (response.StatusCode == HttpStatusCode.NotFound)
            return (FunctionRead.Absent, detail);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            || DeployStepPresence.ReadsAsDenial(body))
            return (FunctionRead.Refused, detail);

        return (FunctionRead.Failed, detail);
    }

    // Why the function is not visible, or null when it is; a reason rather than a bool, because only one of the three endings is worth the wait.
    private static async Task<string?> WaitForFunctionAsync(
        HttpClient http,
        string siteName,
        string siteId,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        log.Step($"Waiting for {FunctionName} to be indexed");

        DateTimeOffset deadline = DateTimeOffset.UtcNow + FunctionVisibleTimeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            var (state, detail) = await ReadFunctionStateAsync(http, siteId, cancellationToken);

            if (state == FunctionRead.Present)
                return null;

            // Out of the loop immediately. Polling a refusal for five minutes produces the same
            // answer as asking once and reports it as something it is not.
            if (state == FunctionRead.Refused)
                return
                    $"Reading {FunctionName} on {siteName} was refused ({detail}). This is a permission on the Function App, " +
                    "not a function that has yet to index - nothing here says the package failed to deploy. " +
                    "Grant this identity read access to the app, then re-run this step.";

            if (state == FunctionRead.Failed)
                return
                    $"Reading {FunctionName} on {siteName} failed ({detail}). The package may well have deployed; " +
                    "this says only that ARM could not be asked whether it did.";

            await Task.Delay(PollInterval, cancellationToken);
        }

        return
            $"The package deployed but {siteName} still does not report {FunctionName} after {FunctionVisibleTimeout.TotalMinutes:N0} minutes. " +
            "The incoming call subscription would have nothing to deliver to.";
    }

    // The probe's view of the same read: classification happens once in ReadFunctionStateAsync, and this maps it to a badge where the wait maps it to a reason.
    private static async Task<DeployStepPresence> ReadFunctionAsync(
        HttpClient http,
        string siteName,
        string siteId,
        CancellationToken cancellationToken)
    {
        var (state, detail) = await ReadFunctionStateAsync(http, siteId, cancellationToken);

        string request = $"GET {siteName}/functions/{FunctionName}";

        return state switch
        {
            // Exists, not present: the probe asks ARM for the named PrepareConversation, the one thing that distinguishes a published app from an empty one.
            FunctionRead.Present => DeployStepPresence
                .Exists(FunctionName)
                .Showing(
                    $"{request} -> {detail}",
                    $"the app holds a function named {FunctionName}, which is the stage every turn starts with"),

            FunctionRead.Absent => DeployStepPresence
                .Missing($"{siteName} holds no {FunctionName}")
                .Showing(
                    $"{request} -> 404",
                    "ARM answered clearly: the site is there and the function is not",
                    "deploy this step to publish eve-functions into the Function App"),

            FunctionRead.Refused => DeployStepPresence
                .Denied($"{FunctionName} could not be read - {detail}")
                .Showing(
                    $"{request} -> refused",
                    detail,
                    "this is a permission, not a missing function; nothing here says the code is absent",
                    "grant this identity read access to the Function App, then check again"),

            _ => DeployStepPresence
                .Unknown($"{FunctionName} could not be read - {detail}")
                .Showing($"{request} -> {detail}")
        };
    }

    // ---- plumbing ---------------------------------------------------------------------------------

    private static string? ReadScmHost(WebSiteResource site)
    {
        string? scm = site.Data.HostNameSslStates?
            .Select(state => state.Name)
            .FirstOrDefault(name => name != null && name.Contains(".scm.", StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(scm))
            return scm;

        string? host = site.Data.DefaultHostName;

        if (string.IsNullOrWhiteSpace(host))
            return null;

        int separator = host.IndexOf('.');
        return separator < 0 ? null : host[..separator] + ".scm" + host[separator..];
    }
}
