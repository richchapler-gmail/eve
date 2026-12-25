using System;

namespace maas.Functions;

// The app settings the fnGenerate, enrich_prompt, Transcribe and Prepare functions read, set by the Call Handler deploy step.
// Read once at startup and checked at use, so a missing one fails the function that needs it and never the whole app.
public sealed record FunctionSettings(
    string? KustoQueryUri,
    string? KustoDatabase,
    string? KeyVaultUri,
    string? AnthropicSecretName,
    string? EventHubNamespace,
    string? EventHubName,
    string? CallerRole)
{
    public const string KustoQueryUriSetting = "MAAS_KUSTO_QUERY_URI";
    public const string KustoDatabaseSetting = "MAAS_KUSTO_DATABASE";
    public const string KeyVaultUriSetting = "MAAS_KEY_VAULT_URI";
    public const string AnthropicSecretNameSetting = "MAAS_ANTHROPIC_SECRET_NAME";
    public const string EventHubNamespaceSetting = "EVENT_HUB_NAMESPACE";
    public const string CallerRoleSetting = "MAAS_CALLER_ROLE";
    public const string DataExplorerClusterIdSetting = "MAAS_DATA_EXPLORER_CLUSTER_ID";
    public const string BaselineModelSetting = "MAAS_BASELINE_MODEL";
    public const string SummarizeModelSetting = "MAAS_SUMMARIZE_MODEL";
    public const string RestateModelSetting = "MAAS_RESTATE_MODEL";
    public const string FoundryEmbeddingsUriSetting = "MAAS_FOUNDRY_EMBEDDINGS_URI";
    public const string TestResourceGroupSetting = "MAAS_TEST_RESOURCE_GROUP";
    public const string DefaultDomainSetting = "MAAS_DEFAULT_DOMAIN";
    public const string EveUsersGroupIdSetting = "MAAS_EVE_USERS_GROUP_ID";

    public const string EmailEndpointSetting = "MAAS_EMAIL_ENDPOINT";
    public const string EmailSenderSetting = "MAAS_EMAIL_SENDER";
    public const string EmailRecipientSetting = "MAAS_EMAIL_RECIPIENT";

    // The host's own storage account, which the lexicon tools keep their files and queue in.
    public const string StorageAccountSetting = "AzureWebJobsStorage__accountName";

    // Written by the Call Handler Code step as the hash of the source it published, so a trial can record which function build it ran on.
    public const string CallHandlerSourceSetting = "MAAS_CALL_HANDLER_SOURCE";

    // The cluster's ARM id, which Prepare reads and starts; an init property so the positional shape the tests build stays as it was.
    public string? DataExplorerClusterId { get; init; }

    // The catalog's default family's newest model as Deploy All resolved it, which a turn runs when it names no model; the app does not read the manifest.
    public string? BaselineModel { get; init; }

    public string? CallHandlerSource { get; init; }

    // The models chunking and restating run on until one is chosen in Settings, as Deploy All resolved deploy-manifest.json's summaryFamilies;
    // TurnSummary's when unset.
    public string? SummarizeModel { get; init; }
    public string? RestateModel { get; init; }

    // What Restate runs on, and Re-Chunk, Distill Chunks and the queue manager until each is given its own in Settings.
    public string RestateModelInForce => RestateModel ?? maas.Data.TurnSummary.RestateModel;

    public string SummaryModelFor(string? instruction)
        => maas.Data.TurnSummary.IsRestate(instruction)
            ? RestateModelInForce
            : SummarizeModel ?? maas.Data.TurnSummary.SummarizeModel;

    // embed_text's model route on the Foundry account, which the app calls as its own identity.
    public string? FoundryEmbeddingsUri { get; init; }

    // The test copies' resource groups by commas, whose bills get_cost gives apart; null where there is no test copy.
    public string? TestResourceGroup { get; init; }

    // Where add_user makes an account and the group it puts it in; null until a deploy that knows them has run.
    public string? DefaultDomain { get; init; }
    public string? EveUsersGroupId { get; init; }

    // Where reports are emailed through, from and to; null on a test copy and until the mail service is made, and then none is sent.
    public string? EmailEndpoint { get; init; }
    public string? EmailSender { get; init; }
    public string? EmailRecipient { get; init; }

    public static FunctionSettings Read(Func<string, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        string? Value(string name)
        {
            string? value = lookup(name)?.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }

        return new FunctionSettings(
            Value(KustoQueryUriSetting)?.TrimEnd('/'),
            Value(KustoDatabaseSetting),
            Value(KeyVaultUriSetting),
            Value(AnthropicSecretNameSetting),
            Value(EventHubNamespaceSetting),
            Value(maas.Data.SendEvent.RecordsHubSetting),
            Value(CallerRoleSetting))
        {
            DataExplorerClusterId = Value(DataExplorerClusterIdSetting),
            TestResourceGroup = Value(TestResourceGroupSetting),
            DefaultDomain = Value(DefaultDomainSetting),
            EveUsersGroupId = Value(EveUsersGroupIdSetting),
            EmailEndpoint = Value(EmailEndpointSetting)?.TrimEnd('/'),
            EmailSender = Value(EmailSenderSetting),
            EmailRecipient = Value(EmailRecipientSetting),
            BaselineModel = Value(BaselineModelSetting),
            CallHandlerSource = Value(CallHandlerSourceSetting),
            SummarizeModel = Value(SummarizeModelSetting),
            RestateModel = Value(RestateModelSetting),
            FoundryEmbeddingsUri = Value(FoundryEmbeddingsUriSetting)
        };
    }

    public static string Required(string? value, string settingName)
        => !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException(
                $"The app setting {settingName} is not set, so this function cannot reach what it names. The Call Handler deploy step sets it.");
}
