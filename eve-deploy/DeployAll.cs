using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using Azure.ResourceManager;
using maas;
using maas.Data;
using maas.Deploy;
using maas.Diagnostics;
using maas.Providers;

namespace maas.DeployFromGitHub;

// Deploy All: the manifest's rows in their order, built by DeployStepCatalog and ordered by DeployScheduler,
// against the instance GitHub deploys, signed in as the workflow's identity. Rows only a person can run are left to a run as the person, eve-service's,
// which runs those rows alone signed in as the owner on his device, and each run counts the other's rows done.
// decision-github-deploys-a-second-instance-beside-the-desktops
public static class DeployAll
{
    private sealed record Outcome(string Id, string Title, string State, string Summary, TimeSpan Elapsed);

    private static async Task<LogEntry> IndexCodeAsync(TokenCredential credential, DeployContext context, string root)
    {
        try
        {
            var client = new DataExplorerClient(DataExplorerCopy.QueryUri(context), DeployAzureDataExplorer.DatabaseName(context), credential, DeployProbe.SilentLog);
            string said = await IndexCode.RunAsync(client, root, Environment.GetEnvironmentVariable("GITHUB_SHA") ?? string.Empty);
            Console.WriteLine(said);
            return Entry(LogLevels.Info, said);
        }
        catch (Exception exception)
        {
            string failed = $"Code index not written, the last one stands: {FailureChain.Describe(exception)}";
            Console.WriteLine($"::warning title=Code index::{OneLine(failed)}");
            return Entry(LogLevels.Error, failed);
        }
    }

    public static async Task<int> RunAsync(string? folder, bool asPerson = false)
    {
        string tenant = Required("AZURE_TENANT_ID");
        string subscription = Required("AZURE_SUBSCRIPTION_ID");
        string? clientId = Environment.GetEnvironmentVariable("AZURE_CLIENT_ID");
        var credential = Credential(tenant);

        string objectId = await SignedInObjectIdAsync(credential);
        var (context, administrator, unreadable) = await ContextReadAsync(credential, tenant, subscription);
        if (asPerson)
            context = WithOwnersCertificates(context, UpdateDesktop.OwnersClone().Root);
        if (!asPerson && StoppedByUnreadableGroup(unreadable))
            return 1;
        // The test instance not made yet deploys nothing and fails nothing; the names step gave the one notice saying so.
        // decision-a-test-instance-not-made-yet-is-a-notice-not-a-failure
        if (WaitsOnThePerson(context))
            return 0;
        var only = (Environment.GetEnvironmentVariable("EVE_DEPLOY_ONLY") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

        // Only the prefix reaches the log: the run's log is public, and the ids in the context are not.
        Console.WriteLine($"Deploying the instance {context.PermanentPrefix} into resource group {context.PermanentResourceGroupName}, {context.Location}, as {(asPerson ? "the person signed in on this device" : "the workflow's identity")}");

        var services = new DeployStepServices(_ => credential, () => objectId, () => context, () => FoundryModels())
        {
            DeclaredStorageAccountName = () => context.DeclaredStorageAccountName,
            SignedInApplicationId = () => clientId,
            Administrator = () => administrator,
            RunningBuild = () => ReleaseNotes.Build(ReleaseNotes.Root()),
            WhatsNew = () => ReleaseNotes.WhatsNew(ReleaseNotes.Root())
        };
        var catalog = DeployStepCatalog.Build(services);
        var steps = DeployStepCatalog.Steps(catalog);
        var declared = catalog.ToDictionary(entry => entry.Declared.Id, entry => entry.Declared, StringComparer.Ordinal);
        var parentOf = catalog.SelectMany(entry => entry.Steps.Select(step => (step.Id, entry.Declared))).ToDictionary(pair => pair.Id, pair => pair.Declared, StringComparer.Ordinal);

        var dependencies = DeploySelection.Dependencies(catalog.SelectMany(entry => entry.Steps.Select(step => new DeployDependencyRow(
            step.Id, step.Title, entry.Declared.Parent, step.AlsoRequires, step.RequiredBy))));
        var titles = steps.ToDictionary(step => step.Id, step => step.Title, StringComparer.Ordinal);

        bool ForPerson(IDeployStep step) => parentOf[step.Id].NeedsPerson || parentOf[step.Id].Instance is not null;
        // The desktop's package is eve-service's own Update Desktop job, which makes it from the owner's clone.
        var selected = steps.Where(step => ForPerson(step) == asPerson && step.Id != DeployDesktopPackage.StepId && (only.Count == 0 || only.Contains(step.Id) || only.Contains(parentOf[step.Id].Id))).ToArray();
        var selectedIds = selected.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);

        // A row left to the person, or outside a narrowed run, is taken as done; a row that needs it and finds it missing says so itself.
        var succeededIds = steps.Select(step => step.Id).Where(id => !selectedIds.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var failedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps.Where(step => ForPerson(step) != asPerson))
            Console.WriteLine($"Left to {(asPerson ? "GitHub" : "the person's run")}: {step.Title}");

        // The person's run says it started before any row runs, so a run that never finishes is still seen in Logs; one that cannot reach Logs
        // fails, since a run nobody can see is how two days of them went unnoticed.
        if (asPerson && !await SendToLogsAsync(credential, context, [Entry(LogLevels.Info, StartedLine(context, selected.Length, DeclaredSettings.FindPath()))]))
            return 4;

        var outcomes = new List<Outcome>();
        var log = new List<LogEntry>();
        var gate = new object();

        void Record(IDeployStep step, string state, string summary, TimeSpan elapsed, bool failed)
        {
            lock (gate)
            {
                outcomes.Add(new Outcome(step.Id, step.Title, state, summary, elapsed));
                if (failed) failedIds.Add(step.Id); else succeededIds.Add(step.Id);
                log.Add(Entry(failed ? LogLevels.Error : LogLevels.Info, $"Deploy step {step.Id} {state.ToLowerInvariant()} in {elapsed.TotalSeconds:0.0}s: {summary}"));
            }
            Console.WriteLine(failed ? $"::error title={step.Title}::{OneLine(summary)}" : $"{state}: {step.Title}: {OneLine(summary)}");
        }

        // Azure stops Data Explorer every night, sometimes under a deploy. platform-the-tenant-stops-the-cluster-every-morning
        var dataExplorer = new ResumeDataExplorer(() => ResumeAsync(credential, context, new ConsoleStepLog("Data Explorer", log, gate)));

        async Task<bool> RunOneAsync(IDeployStep step)
        {
            var started = DateTimeOffset.UtcNow;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var narration = new List<LogEntry>();
            var sink = new ConsoleStepLog(step.Title, narration, gate);
            bool triedAgain = false;

            // The row's story goes to Logs just before its outcome.
            void Finish(string state, string summary, bool failed)
            {
                lock (gate)
                    log.AddRange(ForLogs(narration, asPerson || failed || triedAgain));
                Record(step, state, summary, clock.Elapsed, failed);
            }

            try
            {
                var result = await RetryDeployStep.RunAsync(
                    () => step.RunAsync(context, sink, CancellationToken.None),
                    ex =>
                    {
                        triedAgain = true;
                        lock (gate)
                            LeaveToTheSecondTry(narration);
                        sink.Detail(ex is null
                            ? "Trying again once, Data Explorer stopped during the first try and runs again"
                            : $"Trying again once, the first try failed on the connection: {FailureChain.Describe(ex)}");
                    },
                    result => !result.Succeeded,
                    () => dataExplorer.RanIntoStopAsync(started));
                if (!result.Succeeded)
                {
                    Finish("Failed", result.Summary, failed: true);
                    return false;
                }

                // Asked again once it ran, so a write Azure has not taken reads as one.
                var presence = await DeployProbe.GuardAsync(() => step.CheckAsync(context, CancellationToken.None));
                string state = result.WasSkipped ? (result.AlreadyMatched ? "Matched" : "Skipped") : "Deployed";
                Finish(state, $"{result.Summary}; probe {presence.State}: {presence.Detail}", failed: false);
                return true;
            }
            catch (Exception ex)
            {
                Finish("Failed", FailureChain.Describe(ex), failed: true);
                return false;
            }
        }

        await DeployScheduler.RunAsync(
            selected,
            dependencies,
            DeployConcurrency.DefaultSteps,
            new DeployScheduler.Hooks<IDeployStep, bool>(
                step => step.Id,
                step => DeploySelection.BlockingReason(step.Id, dependencies, selectedIds, succeededIds, failedIds, titles),
                RunOneAsync,
                (step, reason) => Record(step, "Not attempted", reason, TimeSpan.Zero, failed: true),
                (_, _) => { }),
            CancellationToken.None);

        // After the rows, whose schema makes its table. An index that could not be made leaves the last one standing, so it is told and fails no deploy.
        if (!asPerson && only.Count == 0 && ReleaseNotes.Root() is { } root)
            log.Add(await IndexCodeAsync(credential, context, root));

        int failedCount = outcomes.Count(outcome => outcome.State is "Failed" or "Not attempted");
        string verdict = $"Deploy of {context.PermanentPrefix}{(asPerson ? " as the person" : string.Empty)}: {outcomes.Count - failedCount} of {selected.Length} rows done, {failedCount} not";
        Console.WriteLine(verdict);
        log.Add(Entry(failedCount == 0 ? LogLevels.Info : LogLevels.Error, verdict));

        if (folder is not null)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "eve-deploy-run.json"), JsonSerializer.Serialize(outcomes, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(folder, "eve-deploy-run.md"), Summary(outcomes, verdict));
        }

        bool reachedLogs = await SendToLogsAsync(credential, context, log);
        // Last on standard error, since eve-service shows a failed job's last line there as its reason.
        if (failedCount > 0)
            Console.Error.WriteLine(FailureLine(verdict, outcomes.Select(outcome => (outcome.Title, outcome.State, outcome.Summary))));
        return failedCount > 0 ? 1 : asPerson && !reachedLogs ? 4 : 0;
    }

    // What a row said as it ran, some 400 lines a deploy, stays in GitHub's run log; Logs take it whole where it is needed, and an error or a warning always.
    // decision-a-deploy-tells-logs-each-rows-outcome-and-the-story-only-of-one-that-failed
    internal static IEnumerable<LogEntry> ForLogs(IEnumerable<LogEntry> narration, bool whole)
        => narration.Where(entry => whole || entry.Level != LogLevels.Info);

    // A row tried again is judged by its second try, so what the first one failed on is told as a warning, or a stop that was waited out reads as errors.
    internal static void LeaveToTheSecondTry(List<LogEntry> narration)
    {
        for (int at = 0; at < narration.Count; at++)
        {
            if (narration[at].Level == LogLevels.Error)
                narration[at] = narration[at] with { Level = LogLevels.Warn };
        }
    }

    // eve-service runs from its own copy of the repository, which holds no local settings, so the two certificates are read from the owner's clone;
    // those values alone, since the rest of his file aims the desktop and would change what every other row deploys.
    public static DeployContext WithOwnersCertificates(DeployContext context, string? clone)
    {
        if (clone is null)
            return context;
        string path = Path.Combine(clone, DeclaredSettings.LocalFileName);
        var own = DeclaredSettings.LoadFrom(path).Root;
        return context with
        {
            OwnerSettingsFile = path,
            TrustedDeviceCertificate = context.TrustedDeviceCertificate ?? DeclaredSettings.Text(own, HearthDevice.TrustedCertificateSetting),
            BackupCertificate = context.BackupCertificate ?? DeclaredSettings.Text(own, DeployBackupCertificate.CertificateSetting)
        };
    }

    // The person run's first row names the group and the settings file it read, so a run aimed at the wrong group is read in Logs, not guessed.
    internal static string StartedLine(DeployContext context, int rows, string? settingsPath)
        => $"Deploy of {context.PermanentPrefix} as the person: started, {rows} rows, group {context.PermanentResourceGroupName}, settings {settingsPath ?? "none found"}";

    // The verdict and the first row that failed in its own right, since the rows not attempted only repeat it.
    internal static string FailureLine(string verdict, IEnumerable<(string Title, string State, string Summary)> outcomes)
        => outcomes.FirstOrDefault(outcome => outcome.State == "Failed") is { Title: { } title } first
            ? $"{verdict}, first {title}: {OneLine(first.Summary)}"
            : verdict;

    // With no appsettings.json every name is composed from defaults, the resource group "eve" among them, so nothing is deployed to names nobody chose.
    internal static string RequireSettings(string? settingsPath, string searched)
        => settingsPath ?? throw new InvalidOperationException($"{DeclaredSettings.FileName} was not found above {searched}, so nothing is deployed to names made up without it");

    // A cluster that could not be read or would not start leaves the failure that asked as it was, with why beside it.
    internal static async Task<bool> ResumeAsync(TokenCredential credential, DeployContext context, IDeployStepLog log)
    {
        try
        {
            return await DeployAzureDataExplorer.ResumeIfStoppedAsync(context, credential, log, CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.Detail($"Whether it is stopped could not be settled: {FailureChain.Describe(ex)}");
            return false;
        }
    }

    // The instance asked from outside once a run has finished.
    public static async Task<int> CheckHealthAsync()
    {
        var credential = Credential(Required("AZURE_TENANT_ID"));
        var (context, _, unreadable) = await ContextReadAsync(credential, Required("AZURE_TENANT_ID"), Required("AZURE_SUBSCRIPTION_ID"));
        if (StoppedByUnreadableGroup(unreadable))
            return 1;
        return WaitsOnThePerson(context) ? 0 : await CheckHealth.RunAsync(credential, context);
    }

    // The instance's globally unique names, each asked of DNS, before anything is made under one a stranger holds.
    public static async Task<int> CheckNamesAsync()
    {
        var credential = Credential(Required("AZURE_TENANT_ID"));
        var (context, _, unreadable) = await ContextReadAsync(credential, Required("AZURE_TENANT_ID"), Required("AZURE_SUBSCRIPTION_ID"));
        if (StoppedByUnreadableGroup(unreadable))
            return 1;
        if (NoticeWaitsOnThePerson(context))
            return 0;
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var subscriptionResource = await new ArmClient(credential, context.SubscriptionId).GetDefaultSubscriptionAsync();
            var group = (await subscriptionResource.GetResourceGroupAsync(context.PermanentResourceGroupName)).Value;
            await foreach (var resource in group.GetGenericResourcesAsync())
                owned.Add(resource.Data.Name);
        }
        catch (global::Azure.RequestFailedException ex)
        {
            Console.WriteLine($"{context.PermanentResourceGroupName} holds nothing this identity can read yet ({ex.Status})");
        }

        var names = CheckNames.For(context).ToDictionary(name => name.Resource, name => name.Value);
        return await CheckNames.RunAsync(context, resource => Task.FromResult(owned.Contains(names[resource])));
    }

    // In a workflow, a fresh GitHub token for every Entra sign-in, since the one azure/login was handed expires in minutes and a run takes an hour;
    // elsewhere, whoever signed in on this device through the tray's Sign In, then whoever the Azure CLI is signed in as.
    internal static TokenCredential Credential(string tenant)
    {
        string? requestUrl = Environment.GetEnvironmentVariable("ACTIONS_ID_TOKEN_REQUEST_URL");
        string? requestToken = Environment.GetEnvironmentVariable("ACTIONS_ID_TOKEN_REQUEST_TOKEN");
        string? clientId = Environment.GetEnvironmentVariable("AZURE_CLIENT_ID");

        if (string.IsNullOrEmpty(requestUrl) || string.IsNullOrEmpty(requestToken) || string.IsNullOrEmpty(clientId))
        {
            var azureCli = new AzureCliCredential(new AzureCliCredentialOptions { TenantId = tenant, ProcessTimeout = TimeSpan.FromMinutes(2) });
            return maas.Azure.PersonSignIn.Silent(tenant) is { } person ? new ChainedTokenCredential(person, azureCli) : azureCli;
        }

        return new ClientAssertionCredential(tenant, clientId, async cancellationToken =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{requestUrl}&audience=api://AzureADTokenExchange");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", requestToken);
            using var response = await GitHubTokens.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.GetProperty("value").GetString() ?? throw new InvalidOperationException("GitHub returned no token.");
        });
    }

    private static readonly HttpClient GitHubTokens = new() { Timeout = TimeSpan.FromSeconds(30) };

    // The instance's context: its prefix and storage from the workflow or appsettings.json's gitHubDeploy, and the directory ids from its group's tags.
    internal static async Task<(DeployContext Context, string? Administrator)> ContextAsync(TokenCredential credential, string tenant, string subscription)
    {
        var (context, administrator, _) = await ContextReadAsync(credential, tenant, subscription);
        return (context, administrator);
    }

    // As ContextAsync, with why the group could not be read when it exists but would not answer, so a deploy that can reach nothing fails rather than passing green.
    // decision-a-test-deploy-that-cannot-read-its-group-fails
    internal static async Task<(DeployContext Context, string? Administrator, string? Unreadable)> ContextReadAsync(TokenCredential credential, string tenant, string subscription)
    {
        RequireSettings(DeclaredSettings.FindPath(), RepositoryFolder.Searched());
        var naming = DeployNaming.ReadFromAppSettings(out _);
        var desktop = DeployContextBuilder.Compose(tenant, subscription, GenerateTimestamp.Generate(), naming, signedInUser: null,
            storageAccountName: null, new ConfigureSettingsStore(_ => null, (_, _) => { }));
        // test is the first copy and a name in testCopies, such as test02, a further one; any other word deploys nothing, or it would deploy over prod.
        if (Environment.GetEnvironmentVariable("EVE_DEPLOY_INSTANCE")?.Trim().ToLowerInvariant() is { Length: > 0 } instance)
            desktop = instance == "test" ? desktop.AsTestDeploy()
                : desktop.AsTestCopy(instance) ?? throw new InvalidOperationException($"EVE_DEPLOY_INSTANCE is {instance}, which is neither test nor a name in {DeclaredSettings.FileName}'s testCopies.");

        string prefix = Environment.GetEnvironmentVariable("EVE_DEPLOY_PREFIX") is { Length: > 0 } named ? named.Trim() : desktop.GitHubDeployPrefix;
        string? storage = Environment.GetEnvironmentVariable("EVE_DEPLOY_STORAGE") is { Length: > 0 } stored ? stored.Trim() : desktop.GitHubDeployStorageAccountName;
        string? group = Environment.GetEnvironmentVariable("EVE_DEPLOY_RESOURCE_GROUP") is { Length: > 0 } groupNamed ? groupNamed.Trim() : desktop.GitHubDeployDeclaredResourceGroupName;
        var context = (desktop with { GitHubDeployPrefix = prefix, GitHubDeployStorageAccountName = storage, GitHubDeployDeclaredResourceGroupName = group }).ForGitHubDeploy();

        IDictionary<string, string> tags = new Dictionary<string, string>();
        string? unreadable = null;
        try
        {
            var subscriptionResource = await new ArmClient(credential, subscription).GetDefaultSubscriptionAsync();
            tags = (await subscriptionResource.GetResourceGroupAsync(context.PermanentResourceGroupName)).Value.Data.Tags;
        }
        catch (global::Azure.RequestFailedException ex)
        {
            unreadable = UnreadableGroup(context.PermanentResourceGroupName, ex.Status, ex.ErrorCode);
            if (unreadable is null)
                Console.WriteLine($"::warning::{context.PermanentResourceGroupName} could not be read ({ex.Status} {ex.ErrorCode}); eve-service's person rows on the owner's device make it and grant this identity its roles");
        }
        string? Tag(string name) => tags.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;
        if (Tag(DeployGitHubDeployResourceGroup.ApplicationClientIdTag) is null || Tag(DeployGitHubDeployResourceGroup.EveUsersGroupIdTag) is null)
            Console.WriteLine($"::warning::{context.PermanentResourceGroupName} carries no directory ids yet; eve-service's person rows on the owner's device write them");

        // The publisher's address is a person's, so the public log masks it before any step can print it.
        if (Tag(DeployGitHubDeployResourceGroup.PublisherEmailTag) is { } email)
            Console.WriteLine($"::add-mask::{email}");

        return (context with
        {
            MainWritesFrontDoor = Environment.GetEnvironmentVariable("EVE_DEPLOY_WRITES_FRONT_DOOR") == "true",
            ApplicationClientId = Tag(DeployGitHubDeployResourceGroup.ApplicationClientIdTag),
            EveUsersGroupId = Tag(DeployGitHubDeployResourceGroup.EveUsersGroupIdTag),
            DefaultDomain = Tag(DeployGitHubDeployResourceGroup.DefaultDomainTag),
            AddUserTried = Tag(DeployAddUserPermission.TriedTag) is not null,
            PublisherName = Tag(DeployGitHubDeployResourceGroup.PublisherNameTag) ?? context.PublisherName,
            PublisherEmail = Tag(DeployGitHubDeployResourceGroup.PublisherEmailTag) ?? context.PublisherEmail
        }, Tag(DeployGitHubDeployResourceGroup.AdministratorTag), unreadable);
    }

    // A group not found is not made yet, a notice; any other refusal, a 403 above all, is a group that exists and that this run cannot reach.
    internal static string? UnreadableGroup(string group, int status, string? errorCode)
        => status == 404 ? null
            : $"{group} could not be read ({status} {errorCode}), so nothing can be deployed; this identity needs its roles on the group, which eve-service's person rows grant";

    private static bool StoppedByUnreadableGroup(string? unreadable)
    {
        if (unreadable is not null)
            Console.WriteLine($"::error::{unreadable}");
        return unreadable is not null;
    }

    // A test instance whose group eve-service's person rows have not made and tagged yet cannot be deployed by GitHub's identity.
    public static bool WaitsOnThePerson(DeployContext context)
        => context.SharesParents && context.ApplicationClientId is null;

    // The names check, the run's first step, says once that the instance is not made yet; the deploy and health steps then pass over it quietly.
    private static bool NoticeWaitsOnThePerson(DeployContext context)
    {
        if (WaitsOnThePerson(context))
            Console.WriteLine($"::notice::{NotMadeYet(context)}");
        return WaitsOnThePerson(context);
    }

    public static string NotMadeYet(DeployContext context)
        => $"{context.PermanentResourceGroupName} is not made and tagged yet, so nothing is deployed; eve-service's person rows on the owner's device make it";

    // The object id of whoever the workflow signed in as, read from the token's oid claim, since a service principal has no Graph read of itself.
    private static async Task<string> SignedInObjectIdAsync(TokenCredential credential)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext(["https://management.azure.com/.default"]), CancellationToken.None);
        string payload = token.Token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var claims = JsonDocument.Parse(Convert.FromBase64String(payload));
        return claims.RootElement.GetProperty("oid").GetString() ?? throw new InvalidOperationException("The workflow's token carries no oid.");
    }

    // appsettings.json's foundryModelDeployments, read as the desktop reads them.
    private static IReadOnlyList<FoundryModelSpec> FoundryModels()
    {
        string? path = DeployNaming.Locate("appsettings.json");
        if (path is null || JsonNode.Parse(File.ReadAllText(path))?["foundryModelDeployments"] is not JsonArray models)
            return [];
        return models.OfType<JsonObject>()
            .Where(model => model["name"] is not null && model["modelFormat"] is not null && model["modelName"] is not null)
            .Select(model => new FoundryModelSpec(
                model["name"]!.GetValue<string>().Trim(),
                model["modelFormat"]!.GetValue<string>().Trim(),
                model["modelName"]!.GetValue<string>().Trim(),
                model["modelVersion"]?.GetValue<string>().Trim(),
                model["skuName"]?.GetValue<string>() is { Length: > 0 } sku ? sku.Trim() : "GlobalStandard",
                model["capacity"]?.GetValue<int>() ?? 100))
            .ToArray();
    }

    // Onto the instance's own records hub, so its Logs page reads the run as the desktop's Logs read a Deploy All; a run before the hub exists says so and goes on.
    // A try's lines are kept beside the run instead, for main to send: decision-main-writes-a-trys-lines-to-logs
    internal static async Task<bool> SendToLogsAsync(TokenCredential credential, DeployContext context, IReadOnlyList<LogEntry> entries)
    {
        var written = entries.Where(entry => LogLevels.IsWritten(entry.Level, entry.Type)).ToArray();
        try
        {
            if (TryLines.PathFor(context, Environment.GetEnvironmentVariable("RUNNER_TEMP")) is { } kept)
            {
                TryLines.Keep(kept, written, context);
                Console.WriteLine($"Kept {written.Length} lines for main to send to Logs");
                return true;
            }
            await using var writer = new SendEvent(credential, DeployAzureEventHub.FullyQualifiedNamespace(context), SendEvent.RecordsHubName);
            await new EventHubAppLogSink(writer).WriteAsync(written, CancellationToken.None);
            Console.WriteLine($"Sent {entries.Count} lines to {DeployAzureEventHub.NamespaceName(context)}'s Logs");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"::warning::The run's lines did not reach Logs: {OneLine(ex.Message)}");
            return false;
        }
    }

    internal static LogEntry Entry(string level, string message)
        => new(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("n"), level, message, LogTypes.Deploy, Source: LogSource(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")));

    // A person run on the owner's device is named for the device, so Logs do not read it as GitHub's.
    internal static string LogSource(string? gitHubActions)
        => string.IsNullOrEmpty(gitHubActions) ? Environment.MachineName : "github";

    private static string Summary(IReadOnlyList<Outcome> outcomes, string verdict)
    {
        var text = new StringBuilder($"### {verdict}\n\n| Row | State | Took | Summary |\n|---|---|---|---|\n");
        foreach (var outcome in outcomes)
            text.Append($"| {outcome.Title} | {outcome.State} | {outcome.Elapsed.TotalSeconds:0}s | {OneLine(outcome.Summary).Replace("|", "/")} |\n");
        return text.ToString();
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    internal static string Required(string name)
        => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"{name} is not set.");

    // A step's narration on the run's log, each line under its row's title, and held for Logs.
    private sealed class ConsoleStepLog(string title, List<LogEntry> log, object gate) : IDeployStepLog
    {
        public void Step(string message) => Write(LogLevels.Info, message);
        public void Detail(string message) => Write(LogLevels.Info, message);
        public void Success(string message) => Write(LogLevels.Info, message);
        public void Error(string message) => Write(LogLevels.Error, message);
        public void Warning(string message) => Write(LogLevels.Warn, message);

        private void Write(string level, string message)
        {
            Console.WriteLine($"{title}: {OneLine(message)}");
            lock (gate)
                log.Add(Entry(level, $"{title}: {message}"));
        }
    }
}
