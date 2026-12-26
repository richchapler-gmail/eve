using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using maas.Data;
using maas.Providers;


namespace maas.Deploy;

// The prefixes and region every resource name is composed from, as appsettings.json spells them; nullable because
// the file may omit any, and what an omission means is decided once in DeployContextBuilder.
public sealed record DeployNaming(
    string? AzureRegion,
    string? AppRegistrationPrefix,
    string? FoundryAccountPrefix,
    string? FoundryProjectName,
    string? PermanentPrefix)
{
    // Found by walking up from the binary, the search every other configuration read in this
    // repository uses, so a process started from a bin directory finds the repository's own file.
    public static DeployNaming ReadFromAppSettings(out string? path)
    {
        path = Locate("appsettings.json");

        if (path is null)
            return new DeployNaming(null, null, null, null, null);

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;

        return new DeployNaming(
            Text(root, "azureRegion"),
            Text(root, "appRegistrationPrefix"),
            Text(root, "foundryAccountPrefix"),
            Text(root, "foundryProjectName"),
            Text(root, "permanentPrefix"));
    }

    public static string? Locate(string fileName)
        => RepositoryFolder.FindUpward(fileName) is { } folder ? Path.Combine(folder, fileName) : null;

    // Case-insensitively, because the desktop deserializes this same file with
    // PropertyNameCaseInsensitive and the two must not disagree about which keys exist.
    private static string? Text(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
            && root.EnumerateObject().FirstOrDefault(property =>
                string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } match
            ? match.Value.GetString()
            : null;
}

// The one place a DeployContext is composed, so the Deploy tab and the command-line route answer an omitted
// prefix the same way and deploy the same resources.
public static class DeployContextBuilder
{
    public static DeployContext Compose(
        string tenantId,
        string subscriptionId,
        string timestamp,
        DeployNaming naming,
        string? signedInUser,
        string? storageAccountName,
        ConfigureSettingsStore configure)
    {
        ArgumentNullException.ThrowIfNull(naming);
        ArgumentNullException.ThrowIfNull(configure);

        var catalog = DeployManifest.Catalog();
        var settings = DeclaredSettings.Load();
        var declared = settings.Root;

        return new DeployContext(
            tenantId,
            subscriptionId,
            timestamp,
            Or(naming.AzureRegion, "westus3"),
            Or(naming.AppRegistrationPrefix, "appregistration"),
            Or(naming.FoundryAccountPrefix, "foundry"),
            Or(naming.FoundryProjectName, "proj-default"),
            Or(naming.PermanentPrefix, "eve"))
        {
            SignedInUser = signedInUser,
            DeclaredStorageAccountName = storageAccountName,
            PublisherName = DeclaredSettings.Text(declared, "apiManagementPublisherName") ?? "eve",
            PublisherEmail = DeclaredSettings.Text(declared, "apiManagementPublisherEmail") ?? signedInUser,
            TrustedDeviceCertificate = DeclaredSettings.Text(declared, HearthDevice.TrustedCertificateSetting),
            BackupCertificate = DeployBackupCertificate.Named(settings),

            // Declared when the group is not named for the prefix, so the desktop can be pointed at an instance like the one GitHub deploys.
            DeclaredResourceGroupName = DeclaredSettings.Text(declared, "resourceGroup"),

            GitHubDeployPrefix = GitHubDeployText(declared, "permanentPrefix") ?? "eve",
            GitHubDeployStorageAccountName = GitHubDeployText(declared, "storageAccountName"),
            GitHubDeployDeclaredResourceGroupName = GitHubDeployText(declared, "resourceGroup"),
            TestDeployPrefix = TestDeployText(declared, "permanentPrefix") ?? "evetest",
            TestDeployStorageAccountName = TestDeployText(declared, "storageAccountName"),
            TestDeployDeclaredResourceGroupName = TestDeployText(declared, "resourceGroup"),
            TestDeploySharedParentsPrefix = TestDeployText(declared, "sharedParentsPrefix"),
            TestDeploySharedParentsResourceGroupName = TestDeployText(declared, "sharedParentsResourceGroup"),
            TestCopies = TestCopyNames(declared),
            CopyFrom = CopyFromSettings(declared),

            ModelRates = configure.ModelRatesFor(catalog.Models),

            BaselineModel = catalog.DefaultModel,
            RestateModel = catalog.RestateModel,
            SummarizeModel = catalog.SummarizeModel
        };
    }

    // One value of appsettings.json's gitHubDeploy, the instance GitHub deploys; null when the file names none.
    public static string? GitHubDeployText(System.Text.Json.Nodes.JsonObject declared, string key)
        => declared["gitHubDeploy"] is System.Text.Json.Nodes.JsonObject target ? DeclaredSettings.Text(target, key) : null;

    // One value of appsettings.json's testDeploy, the instance a dated branch deploys to; null when the file names none.
    public static string? TestDeployText(System.Text.Json.Nodes.JsonObject declared, string key)
        => declared["testDeploy"] is System.Text.Json.Nodes.JsonObject target ? DeclaredSettings.Text(target, key) : null;

    // appsettings.json's testCopies, the copies beside the first by name; a further one is one more name there.
    public static IReadOnlyList<string> TestCopyNames(System.Text.Json.Nodes.JsonObject declared)
        => declared["testCopies"] is System.Text.Json.Nodes.JsonArray names
            ? names.Select(name => name?.ToString().Trim() ?? string.Empty).Where(name => System.Text.RegularExpressions.Regex.IsMatch(name, "^test[0-9]{2}$")).Distinct(StringComparer.Ordinal).ToArray()
            : [];

    // appsettings.json's copyFrom, the instance this one replaces; null when it names no prefix.
    public static CopySource? CopyFromSettings(System.Text.Json.Nodes.JsonObject declared)
        => declared["copyFrom"] is System.Text.Json.Nodes.JsonObject from && DeclaredSettings.Text(from, "permanentPrefix") is { } prefix
            ? new CopySource(prefix, DeclaredSettings.Text(from, "keyVault"), DeclaredSettings.Text(from, "dataExplorerUri"), DeclaredSettings.Text(from, "database"))
            : null;

    private static string Or(string? declared, string fallback)
        => string.IsNullOrWhiteSpace(declared) ? fallback : declared.Trim();
}
