using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Which of the function app's settings the reconcile removes: every one no deploy step declares, except the ones Azure writes itself.
public static class FunctionAppSettingRemoval
{
    // Every setting the Call Handler step composes, resolved or not, so the reconcile can report the unresolved ones.
    // An unresolved setting is otherwise silent, and silence reads as agreement.
    public const string EmbedTurnNamespaceSetting = maas.Data.SendEvent.EmbedTurnConnection + "__fullyQualifiedNamespace";

    public static readonly IReadOnlyList<string> OwnedSettingNames =
    [
        "AzureWebJobsStorage__accountName",
        "AzureWebJobsStorage__credential",
        maas.Data.StorageContainers.PrefixSetting,
        "EVENT_HUB_NAMESPACE",
        maas.Data.SendEvent.RecordsHubSetting,
        maas.Data.SendEvent.LexiconJobsHubSetting,
        maas.Data.SendEvent.BenchmarkJobsHubSetting,
        EmbedTurnNamespaceSetting,
        FunctionAppSettingNames.KustoQueryUri,
        FunctionAppSettingNames.KustoDatabase,
        FunctionAppSettingNames.KeyVaultUri,
        FunctionAppSettingNames.AnthropicSecretName,
        FunctionAppSettingNames.CallerRole,
        FunctionAppSettingNames.DataExplorerClusterId,
        FunctionAppSettingNames.BaselineModel,
        FunctionAppSettingNames.RestateModel,
        FunctionAppSettingNames.SummarizeModel,
        FunctionAppSettingNames.FoundryEmbeddingsUri,
        FunctionAppSettingNames.TestResourceGroup,
        FunctionAppSettingNames.DefaultDomain,
        FunctionAppSettingNames.EveUsersGroupId,
        FunctionAppSettingNames.GatewayPrincipalId
    ];

    // Every setting a deploy step writes on the app: the Call Handler step's, resolved or not, the source fingerprint Call Handler Code records, and
    // the backup certificate only the owner's run writes, which GitHub's deploy keeps.
    public static IReadOnlyList<string> DeclaredSettingNames { get; } = [.. OwnedSettingNames, DeployAzureCallHandlerCode.FingerprintSettingName, FunctionAppSettingNames.BackupCertificate];

    // Written by App Service, the Functions host, Easy Auth, Application Insights or the portal, so a deploy that removed them would undo the platform.
    public static readonly IReadOnlyList<string> PlatformPrefixes =
    [
        "WEBSITE_",
        "APPSETTING_",
        "AzureWebJobs",
        "FUNCTIONS_",
        "SCM_",
        "APPLICATIONINSIGHTS_",
        "APPINSIGHTS_",
        "DIAGNOSTICS_",
        "DEPLOYMENT_STORAGE_CONNECTION_STRING"
    ];

    // Easy Auth keeps each identity provider's client secret as {PROVIDER}_PROVIDER_AUTHENTICATION_SECRET, Microsoft's as MICROSOFT_PROVIDER_AUTHENTICATION_SECRET.
    public const string ProviderSecretSuffix = "_PROVIDER_AUTHENTICATION_SECRET";

    // Under a platform prefix and still removed, because Flex Consumption does not support them and the platform manages the runtime version itself.
    public static readonly IReadOnlyList<string> UnsupportedOnFlexConsumption = ["FUNCTIONS_EXTENSION_VERSION"];

    public static bool IsPlatformOwned(string name)
        => !UnsupportedOnFlexConsumption.Contains(name, StringComparer.OrdinalIgnoreCase)
           && (PlatformPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
               || name.EndsWith(ProviderSecretSuffix, StringComparison.OrdinalIgnoreCase));

    // Compared without case, so a declared name the app holds in another case is kept rather than removed.
    public static IReadOnlyList<string> NamesToRemove(IEnumerable<string> present, IEnumerable<string> declared)
    {
        var kept = new HashSet<string>(declared, StringComparer.OrdinalIgnoreCase);

        return present
            .Where(name => !kept.Contains(name) && !IsPlatformOwned(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }
}
