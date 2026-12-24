using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;


namespace maas.Deploy;

// The Data Explorer tables of the instance appsettings.json's copyFrom names, copied into this one as the person, who can read the one and write the
// other, so a new instance starts with the past of the one it replaces. decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces
public sealed class DeployDataExplorerCopy : IDeployStep
{
    public const string StepId = "data-explorer-copy";

    // The table read to tell whether the copy has run: every instance has transcripts, and the copy tags every extent it writes.
    private const string ProbeTable = "Transcripts";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataExplorerCopy(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? ExpectedName(DeployContext context)
        => context.CopyFrom?.Database is { } database ? $"{DeployAzureDataExplorer.DatabaseName(context)} from {database}" : null;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    private DataExplorerClient Target(DeployContext context, IDeployStepLog log)
        => new(DataExplorerCopy.QueryUri(context), DeployAzureDataExplorer.DatabaseName(context), _credentialFactory(context.TenantId), log);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (context.CopyFrom is not { DataExplorerUri: { } _, Database: { } database } source)
                return DeployStepPresence.Exists("appsettings.json names no instance to copy from");

            // A copy stopped part-way leaves update policies off, which only another run of the copy puts right.
            var off = await DataExplorerCopy.TablesWithPoliciesOffAsync(Target(context, DeployProbe.SilentLog), cancellationToken);
            if (off.Count > 0)
                return DeployStepPresence.Differs($"update policies are off on {string.Join(", ", off)}, as a stopped copy leaves them");

            string tag = DataExplorerCopy.Tag(source.Prefix);
            string query = $"{ProbeTable} | where extent_tags() has {KustoText.Quote($"ingest-by:{tag}")} | count";
            long copied = long.Parse(KustoTable.Read(await Target(context, DeployProbe.SilentLog).QueryAsync(query, cancellationToken)).First().Raw("Count"));
            return copied > 0
                ? DeployStepPresence.Exists($"{DeployAzureDataExplorer.DatabaseName(context)} holds {copied:N0} transcripts copied from {database}")
                : DeployStepPresence.Missing($"{DeployAzureDataExplorer.DatabaseName(context)} holds nothing copied from {database} yet");
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        if (context.CopyFrom is not { DataExplorerUri: { } uri, Database: { } database } source)
            return DeployStepResult.SkippedAsAlreadyMatched("appsettings.json names no instance to copy from");

        try
        {
            log.Step($"Copying {database} into {DeployAzureDataExplorer.DatabaseName(context)}");
            var outcomes = await DataExplorerCopy.RunAsync(Target(context, log), uri, database, DataExplorerCopy.Tag(source.Prefix), null, log.Detail, cancellationToken);
            var wrong = outcomes.Where(outcome => outcome.State is "Failed" or "Short").ToArray();
            string summary = $"{outcomes.Count(outcome => outcome.State == "Copied")} tables copied, "
                + $"{outcomes.Count(outcome => outcome.State == "Already copied")} already, {wrong.Length} wrong, of {outcomes.Count}";
            if (wrong.Length > 0)
            {
                string named = string.Join(", ", wrong.Select(outcome => $"{outcome.Table} {outcome.State.ToLowerInvariant()}"));
                log.Error($"{summary}: {named}");
                return DeployStepResult.Failed($"{summary}: {named}");
            }

            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["From"] = database });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error("The copy was cancelled; the next run picks up where it stopped, since every table's copy is tagged.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The copy could not run: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
