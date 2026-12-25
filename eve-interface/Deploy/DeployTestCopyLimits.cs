using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// How much of the shared Data Explorer cluster a test copy's requests may use, written by the live eve's deploy alone, so nothing a branch
// tries can slow her answers. decision-test-copies-use-a-limited-share-of-data-explorer
public sealed class DeployTestCopyLimits : IDeployStep
{
    public const string StepId = "data-explorer-test-copy-limits";
    public const string WorkloadGroup = "Test Copies";

    // Of a node with 16 GB and two cores. Over three days a copy's heaviest request held 163 MB and took under two seconds, a whole schema script
    // 22 seconds, and both copies together never had more than six under way.
    public const long MemoryPerRequest = 1024L * 1024 * 1024;
    public const int ThreadsPercentage = 50;
    public const string LongestRequest = "00:02:00";
    public const int RequestsAtOnce = 10;

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployTestCopyLimits(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => WorkloadGroup;

    public string? Publishes(DeployContext context) => $"{WorkloadGroupCommand}\n{ClassificationCommand(Databases(context))}";

    // The first copy's database and each further one's, the same list whether the live eve asks or a copy does.
    public static IReadOnlyList<string> Databases(DeployContext context)
    {
        var live = context with { GitHubDeployPrefix = context.ParentPrefix };
        return [DatabaseOf(live.AsTestDeploy()), .. live.TestCopies.Select(name => DatabaseOf(live.AsTestCopy(name)!))];
    }

    private static string DatabaseOf(DeployContext copy) => DeployAzureDataExplorer.DatabaseName(copy.ForGitHubDeploy());

    // No limit here may be relaxed by the request itself; one left out is the default group's.
    public static string WorkloadGroupCommand { get; } = $".create-or-alter workload_group ['{WorkloadGroup}'] ```{Limits()}```";

    private static string Limits()
    {
        static object Fixed(object value) => new Dictionary<string, object> { ["IsRelaxable"] = false, ["Value"] = value };
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["RequestLimitsPolicy"] = new Dictionary<string, object>
            {
                ["MaxMemoryPerQueryPerNode"] = Fixed(MemoryPerRequest),
                ["MaxFanoutThreadsPercentage"] = Fixed(ThreadsPercentage),
                ["MaxExecutionTime"] = Fixed(LongestRequest)
            },
            ["RequestRateLimitPolicies"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["IsEnabled"] = true,
                    ["Scope"] = "WorkloadGroup",
                    ["LimitKind"] = "ConcurrentRequests",
                    ["Properties"] = new Dictionary<string, object> { ["MaxConcurrentRequests"] = RequestsAtOnce }
                }
            }
        });
    }

    // Sorted by the database a request is sent to, which holds whoever sends it: the copy's app, its deploy or its ingestion.
    public static string Classification(IReadOnlyList<string> databases)
        => $"iff(request_properties.current_database in~ ({Quoted(databases)}), \"{WorkloadGroup}\", \"default\")";

    public static string ClassificationCommand(IReadOnlyList<string> databases)
        => $".alter cluster policy request_classification '{{\"IsEnabled\":true}}' <| {Classification(databases)}";

    // The rule asked of one database by a plain query, so a copy's try proves it before the live eve's deploy writes it.
    public static string ClassificationQuery(string database, IReadOnlyList<string> databases)
        => $"let request_properties = dynamic({{\"current_database\": \"{database}\"}}); print Group = {Classification(databases)}";

    // What the copies' requests used over the last day, beside everybody else's, and which group each was sorted into.
    public static string UsageCommand(IReadOnlyList<string> databases)
        => $".show commands-and-queries | where StartedOn > ago(1d) | extend Copy = Database in~ ({Quoted(databases)}) "
            + "| summarize Requests = count(), Megabytes = max(MemoryPeak) / 1048576, Processor = max(TotalCpu), Longest = max(Duration), "
            + "Throttled = countif(State == 'Throttled') by Copy, WorkloadGroup | order by Copy desc, WorkloadGroup asc";

    private static string Quoted(IReadOnlyList<string> databases) => string.Join(", ", databases.Select(database => $"\"{database}\""));

    private async Task<DataExplorerClient?> OpenAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var credential = _credentialFactory(context.TenantId);
        return await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken) is { } located
            ? new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log)
            : null;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (context.SharesParents)
                return DeployStepPresence.Exists("the live eve's deploy sets what a copy may use");
            if (await OpenAsync(context, DeployProbe.SilentLog, cancellationToken) is not { } kusto)
                return DeployStepPresence.Missing(WorkloadGroup);

            string? group = await kusto.TryShowAsync($".show workload_group ['{WorkloadGroup}']", cancellationToken);
            string? policy = await kusto.TryShowAsync(".show cluster policy request_classification", cancellationToken);
            return Judge(group, policy, Databases(context));
        });

    // The group's limits and the classification, read back; the cluster prints both as JSON of its own, so each value is looked for, not the text.
    public static DeployStepPresence Judge(string? group, string? policy, IReadOnlyList<string> databases)
    {
        if (group is null || !group.Contains(WorkloadGroup, StringComparison.Ordinal))
            return DeployStepPresence.Missing(WorkloadGroup);
        var absent = new[] { $"{MemoryPerRequest}", $"{ThreadsPercentage}", LongestRequest, $"{RequestsAtOnce}" }
            .Where(value => !Holds(group, value)).ToList();
        if (absent.Count > 0)
            return DeployStepPresence.Differs($"{WorkloadGroup} does not hold {string.Join(", ", absent)}");
        var unsorted = databases.Where(database => !Holds(policy, database)).ToList();
        return unsorted.Count > 0
            ? DeployStepPresence.Differs($"requests to {string.Join(", ", unsorted)} are not sorted into {WorkloadGroup}")
            : DeployStepPresence.Exists($"{WorkloadGroup} limits {string.Join(", ", databases)}");
    }

    private static bool Holds(string? text, string word) => text is not null && Regex.IsMatch(text.Replace("\\u0022", "\"", StringComparison.Ordinal), $@"\b{word}\b");

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        try
        {
            var kusto = await OpenAsync(context, log, cancellationToken)
                ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
            foreach (string line in ReadUsage(await kusto.TryShowAsync(UsageCommand(Databases(context)), cancellationToken)))
                log.Detail(line);

            if (context.SharesParents)
            {
                string mine = DeployAzureDataExplorer.DatabaseName(context);
                string sorted = DataExplorerTables.ReadCell(await kusto.QueryAsync(ClassificationQuery(mine, Databases(context)), cancellationToken), "Group");
                return sorted == WorkloadGroup
                    ? DeployStepResult.Skipped($"The live eve's deploy sets what a copy may use; its rule sorts {mine} into {WorkloadGroup}")
                    : DeployStepResult.Failed($"The rule sorts {mine} into {sorted}, not {WorkloadGroup}");
            }

            // The group first, since a request sorted into a group that is not there runs in the default one.
            await kusto.ExecuteAsync($"limiting {WorkloadGroup}", WorkloadGroupCommand, cancellationToken);
            await kusto.ExecuteAsync($"sorting the copies' requests into {WorkloadGroup}", ClassificationCommand(Databases(context)), cancellationToken);
            return DeployStepResult.Ok(WorkloadGroup, new Dictionary<string, string> { ["Name"] = WorkloadGroup });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{WorkloadGroup} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // One line for each side and group, so a limit set too low shows as requests turned away.
    public static IReadOnlyList<string> ReadUsage(string? response)
    {
        if (response is null)
            return ["What the copies use could not be read"];
        using var document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("Tables")[0].GetProperty("Rows").EnumerateArray()
            .Select(row => $"{(row[0].ToString() is "1" or "True" or "true" ? "Copies" : "Everybody else")} in {row[1]} over a day: {row[2]} requests, at most {row[3]} MB, {row[4]} of processor, {row[5]} long, {row[6]} turned away")
            .ToList();
    }
}
