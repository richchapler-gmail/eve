using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;


namespace maas.Deploy;

// Eve's database schema as one ARM database script; the table and function rows after it confirm what it made and run what it cannot hold.
// decision-the-database-schema-is-one-arm-script
public sealed class DeployDataExplorerSchema : IDeployStep
{
    public const string StepId = "data-explorer-schema";
    public const string Title = "Data Explorer Schema";

    private const string TemplateResource = "eve.Deploy.azure-data-explorer-schema.json";
    private const string ClusterApiVersion = "2023-08-15";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataExplorerSchema(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    string IDeployStep.Title => Title;

    public string? ExpectedName(DeployContext context) => DataExplorerSchemaScript.ScriptName(context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    private static string ScriptUri(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}" +
           $"/providers/Microsoft.Kusto/clusters/{DeployAzureDataExplorer.ClusterName(context)}/databases/{DeployAzureDataExplorer.DatabaseName(context)}" +
           $"/scripts/{DataExplorerSchemaScript.ScriptName(context)}?api-version={ClusterApiVersion}";

    public static string Content(DeployContext context) => DataExplorerSchemaScript.Content(DataExplorerSchemaScript.Commands(context.FoundryAccountName));

    public static Dictionary<string, string> TemplateParameters(DeployContext context, string content) => new()
    {
        ["clusterName"] = DeployAzureDataExplorer.ClusterName(context),
        ["databaseName"] = DeployAzureDataExplorer.DatabaseName(context),
        ["scriptName"] = DataExplorerSchemaScript.ScriptName(context),
        ["scriptContent"] = content,
        ["forceUpdateTag"] = DataExplorerSchemaScript.Tag(content)
    };

    // The script in place is this script when its tag is this script's hash and it last ran to the end.
    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            string tag = DataExplorerSchemaScript.Tag(Content(context));
            using var response = await http.GetAsync(ScriptUri(context), cancellationToken);
            var evidence = new List<string> { $"GET scripts/{DataExplorerSchemaScript.ScriptName(context)} -> {(int)response.StatusCode}" };
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(DataExplorerSchemaScript.ScriptName(context)).Showing([.. evidence]);

            var (liveTag, state) = Read(await response.Content.ReadAsStringAsync(cancellationToken));
            evidence.Add($"forceUpdateTag {liveTag ?? "absent"}, this script's {tag}; provisioningState {state ?? "absent"}");
            if (!string.Equals(liveTag, tag, StringComparison.Ordinal))
                return DeployStepPresence.Differs($"the schema script in place is not this one ({liveTag ?? "no tag"}, this one {tag})").Showing([.. evidence]);
            if (!string.Equals(state, "Succeeded", StringComparison.OrdinalIgnoreCase))
                return DeployStepPresence.Differs($"the schema script last ended {state ?? "unread"}").Showing([.. evidence]);
            return DeployStepPresence.Exists($"{DataExplorerSchemaScript.ScriptName(context)} {tag}").Showing([.. evidence]);
        });

    public static (string? Tag, string? State) Read(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return (null, null);
        string? Text(string name) => properties.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return (Text("forceUpdateTag"), Text("provisioningState"));
    }

    // Each ordered rename and drop the live table still needs, run one at a time so a deploy stopped part way resumes; a cluster not yet made has none.
    private async Task RenameColumnsAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var credential = _credentialFactory(context.TenantId);
        var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
        if (located is null)
            return;
        var kusto = new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, log);
        foreach (var rename in DataExplorerSchemaScript.ColumnRenames)
        {
            string? schema = await kusto.ReadExistingSchemaAsync(rename.Table, cancellationToken);
            var live = schema is null ? null : DataExplorerSchemaScript.ColumnNames(schema);
            foreach (string command in DataExplorerSchemaScript.RenameCommands(rename, live, DataExplorerTables.RoutingFunctionCommand(rename.Table)))
                await kusto.ExecuteAsync(command.StartsWith(".rename ", StringComparison.Ordinal) ? $"Renaming {rename.Table}.{rename.From} to {rename.To}" : $"Declaring {rename.Table}'s routing function with the new name", command, cancellationToken);
        }
        foreach (string table in DataExplorerSchemaScript.ColumnDrops.Select(drop => drop.Table).Distinct(StringComparer.Ordinal))
        {
            string? schema = await kusto.ReadExistingSchemaAsync(table, cancellationToken);
            var live = schema is null ? null : DataExplorerSchemaScript.ColumnNames(schema);
            foreach (string command in DataExplorerSchemaScript.DropCommands(table, live, DataExplorerTables.RoutingFunctionCommand(table)))
                await kusto.ExecuteAsync(command.StartsWith(".drop ", StringComparison.Ordinal) ? $"Dropping {command.Split(' ')[2]}, as the owner ordered" : $"Declaring {table}'s routing function without the dropped columns", command, cancellationToken);
        }
    }

    // What the owner said yes to deleting, each counted at the moment it goes, since a count made earlier says nothing of what has been written since.
    private async Task DropRetiredAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var credential = _credentialFactory(context.TenantId);
        if (await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken) is not { } located)
            return;
        var kusto = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log);
        async Task<long> CountAsync(string query) => long.Parse(KustoTable.Read(await kusto.QueryAsync(query, cancellationToken)).First().Raw("Rows"), System.Globalization.CultureInfo.InvariantCulture);

        await kusto.ExecuteAsync($"Dropping {DataExplorerSchemaScript.RetiredFunction}, as the owner agreed", DataExplorerSchemaScript.RetiredFunctionCommand, cancellationToken);

        if (await kusto.ReadExistingSchemaAsync(EveTables.SilverChunks, cancellationToken) is not null)
        {
            long rows = await CountAsync(DataExplorerSchemaScript.RetiredSilverCount);
            var (command, refusal) = DataExplorerSchemaScript.RetiredSilverCommand(rows);
            if (refusal is not null)
                log.Warning(refusal);
            if (command is not null)
                await kusto.ExecuteAsync($"Deleting {rows} old rows from {EveTables.SilverChunks}, as the owner agreed", command, cancellationToken);
        }

        IReadOnlyList<string>? exports = null;
        foreach (string table in DataExplorerSchemaScript.RetiredTables)
        {
            if (await kusto.ReadExistingSchemaAsync(table, cancellationToken) is null)
                continue;
            exports ??= KustoTable.Read(await kusto.ShowAsync(".show continuous-exports | project Name", cancellationToken)).Select(row => row.Text("Name") ?? "").ToList();
            var (commands, refusal) = DataExplorerSchemaScript.RetiredTableCommands(table, await CountAsync($"{table} | summarize Rows = count()"), exports);
            if (refusal is not null)
                log.Warning(refusal);
            foreach (string command in commands)
                await kusto.ExecuteAsync($"Dropping the empty {table}, as the owner agreed", command, cancellationToken);
        }
    }

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            await RenameColumnsAsync(context, log, cancellationToken);
            await DropRetiredAsync(context, log, cancellationToken);

            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);
            var commands = DataExplorerSchemaScript.Commands(context.FoundryAccountName);
            string content = DataExplorerSchemaScript.Content(commands);
            string tag = DataExplorerSchemaScript.Tag(content);
            log.Step($"Applying {LogDetail.Plural(commands.Count, "command")} as one database script, {LogDetail.Plural(content.Length, "char")}, tag {tag}");

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(context, content));
            await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, $"{DeployAzureDataExplorer.ClusterName(context)}-{DataExplorerSchemaScript.ScriptName(context)}", body, TimeSpan.FromMinutes(20), log, cancellationToken);

            string summary = $"{DataExplorerSchemaScript.ScriptName(context)} applied, tag {tag}";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string>
            {
                ["Name"] = DataExplorerSchemaScript.ScriptName(context),
                ["Commands"] = commands.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Tag"] = tag
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error("The schema script was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The schema script failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
