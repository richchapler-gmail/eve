using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// One shared function in Eve's Azure Data Explorer database, declared and read back body for body; fnEmbed also carries the cluster policies its call needs.
// decision-every-table-in-data-explorer-is-its-own-deploy-row
public sealed class DeployDataExplorerFunction : IDeployStep
{
    public const string StepIdPrefix = "data-explorer-function-";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly string _name;

    public DeployDataExplorerFunction(Func<string, TokenCredential> credentialFactory, string name)
    {
        _credentialFactory = credentialFactory;
        _name = name;
    }

    public static string StepIdFor(string name) => StepIdPrefix + name.ToLowerInvariant();

    public string Id => StepIdFor(_name);

    public string Title => _name;

    public string ResourceType => "Function";

    public string Description => _name == EmbeddingFunction.Name
        ? $"Admits the live eve's Foundry account and each test copy's in the cluster's callout policy and lets the cluster's identity call them, which only her own deploy may write, and confirms both and {_name}, which the schema script declares on the Foundry embedding model."
        : $"Confirms {_name}, which the schema script declares, has the body its declaration gives.";

    // The Foundry account only changes the body of fnEmbed, never what any function reads, so a placeholder serves for the dependency.
    // After the schema script, which declares it; the Foundry account only changes fnEmbed's body, so a placeholder serves for the dependency.
    public string? AlsoRequires => string.Join(", ", [DeployDataExplorerSchema.Title, .. DataExplorerTables.Functions("account").Single(function => function.Name == _name).Requires]);

    public string? ExpectedName(DeployContext context) => _name;

    public string? Publishes(DeployContext context)
        => string.Join("\n", Declaration(context, _name).Commands.Select(command => command.Command).Where(command => !DataExplorerSchemaScript.RunsInItsRow(command))
            .Concat(CommandsInItsRow(context, _name).Select(command => command.Command)));

    private static DataExplorerFunctionDefinition Declaration(DeployContext context, string name)
        => DataExplorerTables.Functions(context.FoundryAccountName).Single(function => function.Name == name);

    // What a database script cannot hold, a drop or a policy of the whole cluster. The live eve's deploy writes those policies for every test copy, and a
    // copy's writes none, since a policy there is hers too. decision-main-writes-the-policies-of-the-shared-cluster
    public static IReadOnlyList<(string Description, string Command)> CommandsInItsRow(DeployContext context, string name)
    {
        var commands = Declaration(context, name).Commands.Where(command => DataExplorerSchemaScript.RunsInItsRow(command.Command));
        if (context.SharesParents)
            return [.. commands.Where(command => !DataExplorerSchemaScript.IsOfTheWholeCluster(command.Command))];
        return name != EmbeddingFunction.Name
            ? [.. commands]
            : [.. commands, .. context.TestCopyContexts().Select(copy => ($"admitting {copy.FoundryAccountName} in the callout policy", EmbeddingFunction.CalloutPolicyCommand(copy.FoundryAccountName)))];
    }

    // The live eve's account and each copy's that the policy, as the cluster prints it, does not name; every one when it could not be read.
    public static IReadOnlyList<string> AccountsNotAdmitted(DeployContext context, string? calloutPolicy)
        => [.. context.TestCopyContexts().Select(copy => copy.FoundryAccountName).Prepend(context.FoundryAccountName)
            .Where(account => !Regex.IsMatch(calloutPolicy ?? "", $@"\b{Regex.Escape(account)}\b", RegexOptions.IgnoreCase))];

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
            if (located is null)
                return DeployStepPresence.Missing($"no Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)}");

            var kusto = new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, DeployProbe.SilentLog);
            var definition = Declaration(context, _name);
            var evidence = new List<string>();

            string declared = definition.Commands.Single(command => command.Command.StartsWith(".create-or-alter function", StringComparison.Ordinal)).Command;
            string? live = await kusto.TryShowAsync($".show function {_name}", cancellationToken);
            bool matches = live is not null && DataExplorerTables.BodiesMatch(DataExplorerTables.ReadCell(live, "Body"), declared);
            evidence.Add($"{_name} {(live is null ? "absent" : matches ? "matches its declaration" : "differs from its declaration")}");
            if (!matches)
                return (live is null ? DeployStepPresence.Missing(_name) : DeployStepPresence.Differs($"{_name} differs from its declaration")).Showing([.. evidence]);

            if (_name == EmbeddingFunction.Name && context.SharesParents)
                evidence.Add("the live eve's deploy writes the cluster's callout and managed identity policies");
            else if (_name == EmbeddingFunction.Name)
            {
                string? callout = await kusto.TryShowAsync(".show cluster policy callout", cancellationToken);
                var refused = AccountsNotAdmitted(context, callout);
                evidence.Add($"callout policy {(callout is null ? "unreadable" : refused.Count == 0 ? "admits every account" : "does not admit " + string.Join(", ", refused))}");
                if (refused.Count > 0)
                    return DeployStepPresence.Differs($"the callout policy does not admit {string.Join(", ", refused)}, so every {_name} call there is refused").Showing([.. evidence]);

                string? identity = await kusto.TryShowAsync(".show cluster policy managed_identity", cancellationToken);
                bool allows = identity?.Contains("AzureAI", StringComparison.Ordinal) == true;
                evidence.Add($"managed identity policy {(identity is null ? "unreadable" : allows ? "lets the cluster call Azure OpenAI" : "does not let the cluster call Azure OpenAI")}");
                if (!allows)
                    return DeployStepPresence.Differs($"the cluster's managed identity policy does not allow AzureAI, so every {_name} call is refused").Showing([.. evidence]);
            }

            return DeployStepPresence.Exists(_name).Showing([.. evidence]);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
                ?? throw new InvalidOperationException($"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist. Run the Azure Data Explorer step first.");
            var kusto = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log);

            // The schema script declared the function; what it cannot hold runs here.
            foreach (var (description, command) in CommandsInItsRow(context, _name))
                await kusto.ExecuteAsync(description, command, cancellationToken);

            log.Success($"{_name} is declared");
            return DeployStepResult.Ok(_name, new Dictionary<string, string> { ["Name"] = _name, ["Database"] = located.DatabaseName });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{_name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{_name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
