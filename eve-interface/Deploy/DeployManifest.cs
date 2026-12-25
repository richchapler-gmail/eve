using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// Reads deploy-manifest.json and hands the deploy engine what it declares: every Deploy row with its place, title and edges, every resource's checked settings, and every grant.
// Create bodies stay typed C#, and the tests hold the two together.
public sealed record ManifestResource(
    string Id,
    string Name,
    string Type,
    string ApiVersion,
    string Lifetime,
    IReadOnlyList<PermanentSetting> Settings,
    IReadOnlyList<PermanentGrant> Grants)
{
    public bool IsPermanent => string.Equals(Lifetime, "permanent", StringComparison.OrdinalIgnoreCase);

    // Which channel's turns carry this resource's Azure cost, as written: desktop or shared.
    public string CostTieOff { get; init; } = string.Empty;
}

public sealed record ManifestRole(string Name, string Id, bool ResolveByName);

// One row of the Deploy tab as the manifest declares it: where it sits, what it is called and what it waits on.
// Generate names a builder that stands for many rows; RoleAssignment names the grantee and resource a DeployRoleAssignment row grants on.
public sealed record DeployManifestStep(
    string Id,
    string Title,
    string? Parent,
    string ResourceType,
    string Description,
    IReadOnlyList<string> AlsoRequires,
    IReadOnlyList<string> RequiredBy,
    IReadOnlyList<string> RequiredByGenerated,
    string? Placement,
    string? Generate,
    DeployManifestRoleAssignment? RoleAssignment,

    // "gitHubDeploy" for a row the desktop runs against the instance GitHub deploys rather than its own; null for its own.
    string? Instance = null,

    // A row only a person can run, because it writes the directory, a secret's value or this computer; eve-deploy leaves it to the desktop.
    bool NeedsPerson = false,

    // A test instance's row that every further copy in testCopies gets too; one that says nothing stays the first copy's alone, so a permission
    // given for one try never spreads. decision-test-copies-share-one-storage-account
    bool EachCopy = false)
{
    public const string GitHubDeployInstance = "gitHubDeploy";
    public const string TestDeployInstance = "testDeploy";

    public static string? Join(IReadOnlyList<string> titles) => titles.Count == 0 ? null : string.Join(", ", titles);
}

// OnceMade is a resource a deploy may not have been able to make yet, so its grant waits for the run after it.
public sealed record DeployManifestRoleAssignment(string Grantee, string Resource, bool OnceMade = false);

public static class DeployManifest
{
    private const string FileName = "deploy-manifest.json";

    private static readonly object Gate = new();
    private static JsonDocument? _document;

    // Parsed once. The file is embedded beside the engine and does not change while the app runs.
    private static JsonDocument Document
    {
        get
        {
            lock (Gate)
            {
                return _document ??= JsonDocument.Parse(ReadFile());
            }
        }
    }

    private static string ReadFile()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "Deploy", FileName);

        if (File.Exists(beside))
            return File.ReadAllText(beside);

        // From the clone, so the test project reads the same file the app does rather than a copy, which is the whole point of there being one manifest.
        string inClone = Path.Combine("eve-interface", "Deploy", FileName);

        if (RepositoryFolder.FindUpward(inClone) is { } root)
            return File.ReadAllText(Path.Combine(root, inClone));

        throw new FileNotFoundException($"{FileName} was not found. The deploy engine cannot check a permanent resource without the declaration of what it must be.");
    }

    // Role name to GUID in one place; where ResolveByName is true the GUID is a recorded observation and the code asks the subscription.
    public static IReadOnlyList<ManifestRole> Roles()
    {
        if (!Document.RootElement.TryGetProperty("roles", out var roles))
            return Array.Empty<ManifestRole>();

        return roles.EnumerateObject()
            .Where(role => role.Value.ValueKind == JsonValueKind.Object)
            .Select(role => new ManifestRole(
                role.Name,
                role.Value.TryGetProperty("id", out var id) ? id.GetString() ?? string.Empty : string.Empty,
                role.Value.TryGetProperty("resolveByName", out var resolve) && resolve.ValueKind == JsonValueKind.True))
            .ToArray();
    }

    public static string RoleId(string roleName)
        => Roles().FirstOrDefault(role => string.Equals(role.Name, roleName, StringComparison.OrdinalIgnoreCase))?.Id
           ?? throw new InvalidOperationException($"Role '{roleName}' is not declared in {FileName}. A grant the manifest does not declare is a grant nobody reviewed.");

    // Every row of the Deploy tab, in the order the tree draws them under their parent; entries without an id are comments.
    public static IReadOnlyList<DeployManifestStep> Steps()
        => Document.RootElement.GetProperty("steps")
            .EnumerateArray()
            .Where(element => element.TryGetProperty("id", out _))
            .Select(ReadStep)
            .ToArray();

    // The rows with each further copy's beside them, named for it, such as test02-deploy-key-vault and Test02 Deploy Key Vault, and after every row
    // of the first copy's, so a parent is always named before its child.
    public static IReadOnlyList<(DeployManifestStep Step, DeployManifestStep Original, string? Copy)> StepsWithCopies(IReadOnlyList<string> copies)
    {
        var declared = Steps();
        var each = declared.Where(step => step.EachCopy).ToArray();
        var ids = each.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
        var titles = each.Select(step => step.Title).ToHashSet(StringComparer.Ordinal);

        return
        [
            .. declared.Select(step => (step, step, (string?)null)),
            .. copies.SelectMany(copy => each.Select(step => (step with
            {
                Id = Named(step.Id, copy),
                Title = Titled(step.Title, copy),
                Parent = step.Parent is { } parent && ids.Contains(parent) ? Named(parent, copy) : step.Parent,
                ResourceType = Titled(step.ResourceType, copy),
                AlsoRequires = step.AlsoRequires.Select(title => titles.Contains(title) ? Titled(title, copy) : title).ToArray()
            }, step, (string?)copy)))
        ];

        static string Named(string id, string copy) => id.Replace("test-deploy", $"{copy}-deploy", StringComparison.Ordinal);
        static string Titled(string title, string copy) => title.Replace("Test Deploy", $"{char.ToUpperInvariant(copy[0])}{copy[1..]} Deploy", StringComparison.Ordinal);
    }

    public static DeployManifestStep Step(string id)
        => Steps().FirstOrDefault(step => step.Id == id)
           ?? throw new InvalidOperationException($"Step '{id}' is not declared in {FileName}.");

    private static DeployManifestStep ReadStep(JsonElement element)
    {
        static IReadOnlyList<string> List(JsonElement parent, string name)
            => parent.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(item => item.GetString() ?? string.Empty).Where(item => item.Length > 0).ToArray()
                : Array.Empty<string>();

        static string? Optional(JsonElement parent, string name)
            => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        DeployManifestRoleAssignment? role = element.TryGetProperty("roleAssignment", out var assignment) && assignment.ValueKind == JsonValueKind.Object
            ? new DeployManifestRoleAssignment(Text(assignment, "grantee"), Text(assignment, "resource"),
                assignment.TryGetProperty("onceMade", out var onceMade) && onceMade.ValueKind == JsonValueKind.True)
            : null;

        return new DeployManifestStep(
            Text(element, "id"),
            Optional(element, "title") ?? string.Empty,
            Optional(element, "parent"),
            Optional(element, "resourceType") ?? string.Empty,
            Optional(element, "description") ?? string.Empty,
            List(element, "alsoRequires"),
            List(element, "requiredBy"),
            List(element, "requiredByGenerated"),
            Optional(element, "placement"),
            Optional(element, "generate"),
            role,
            Optional(element, "instance"),
            element.TryGetProperty("needsPerson", out var needsPerson) && needsPerson.ValueKind == JsonValueKind.True,
            element.TryGetProperty("eachCopy", out var eachCopy) && eachCopy.ValueKind == JsonValueKind.True);
    }

    private static global::maas.Data.ModelCatalog? _catalog;

    // The models Eve may run on and the default family, read once; the reader is shared with the harness, which has no manifest engine.
    public static global::maas.Data.ModelCatalog Catalog()
    {
        lock (Gate)
        {
            return _catalog ??= global::maas.Data.ModelCatalog.Read(Document.RootElement, FileName);
        }
    }

    public static IReadOnlyList<global::maas.Data.CatalogModel> CatalogModels() => Catalog().Models;

    // The manifest as it is on disk, for the Manifest window that shows it raw.
    public static string RawText() => ReadFile();

    // Every resource, with its tokens resolved against this deployment.
    public static IReadOnlyList<ManifestResource> Resources(DeployContext context)
        => Document.RootElement.GetProperty("resources")
            .EnumerateArray()
            .Select(element => Read(element, context))
            .ToArray();

    public static ManifestResource Resource(string id, DeployContext context)
        => Resources(context).FirstOrDefault(resource => resource.Id == id)
           ?? throw new InvalidOperationException($"Resource '{id}' is not declared in {FileName}.");

    // The checked set for one resource, which is what PermanentResourceCheck.Evaluate compares
    // against. This is the method that makes the manifest the sender rather than a restatement.
    public static IReadOnlyList<PermanentSetting> SettingsFor(string id, DeployContext context)
        => Resource(id, context).Settings;

    public static IReadOnlyList<PermanentGrant> GrantsFor(string id, DeployContext context)
        => Resource(id, context).Grants;

    // A group's members are people, so they live in the local settings file under the key the manifest's membersFrom names, never in a tracked file.
    public static JsonArray DeclaredMembers(string id)
    {
        var resource = Document.RootElement.GetProperty("resources").EnumerateArray()
            .FirstOrDefault(entry => entry.TryGetProperty("id", out var value) && value.GetString() == id);

        return resource.ValueKind == JsonValueKind.Object && Text(resource, "membersFrom") is { Length: > 0 } key
            ? DeclaredSettings.List(DeclaredSettings.Load().Root, key)
            : [];
    }

    public static IReadOnlyList<string> MembersFor(string id) => Members(DeclaredMembers(id));

    public static IReadOnlyList<(string Email, string DisplayName)> MembersToCreateFor(string id) => MembersToCreate(DeclaredMembers(id));

    // Each member's address, trimmed, the blanks left out.
    public static IReadOnlyList<string> Members(JsonArray members)
        => members.OfType<System.Text.Json.Nodes.JsonObject>()
            .Select(member => DeclaredSettings.Text(member, "email"))
            .OfType<string>()
            .ToArray();

    // The members marked create, with the name each is created under: accounts of this tenant the row makes when Entra does not hold them.
    public static IReadOnlyList<(string Email, string DisplayName)> MembersToCreate(JsonArray members)
        => members.OfType<System.Text.Json.Nodes.JsonObject>()
            .Where(member => member["create"] is System.Text.Json.Nodes.JsonValue create && create.TryGetValue(out bool yes) && yes)
            .Select(member => (DeclaredSettings.Text(member, "email"), DeclaredSettings.Text(member, "displayName")))
            .Where(member => member.Item1 is not null && member.Item2 is not null)
            .Select(member => (member.Item1!, member.Item2!))
            .ToArray();

    // The api-version for one resource type, written once.
    // Takes no DeployContext because an api-version does not vary by deployment, so a probe can read it before a context exists.
    public static string ApiVersion(string id)
    {
        var element = Document.RootElement.GetProperty("resources")
            .EnumerateArray()
            .FirstOrDefault(resource => resource.TryGetProperty("id", out var value) && value.GetString() == id);

        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Resource '{id}' is not declared in {FileName}, so its api-version is unknown.");

        string version = Text(element, "apiVersion");

        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException($"Resource '{id}' declares no apiVersion in {FileName}.");

        return version;
    }

    // The declared value of one setting, read without a DeployContext so a step can use it before a context exists.
    // Throws when the declaration is missing, because a default here would recreate the unchecked-default problem.
    public static string DeclaredValue(string id, string path)
    {
        var resource = Document.RootElement.GetProperty("resources")
            .EnumerateArray()
            .FirstOrDefault(entry => entry.TryGetProperty("id", out var value) && value.GetString() == id);

        if (resource.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Resource '{id}' is not declared in {FileName}, so '{path}' has no declared value.");

        if (!resource.TryGetProperty("settings", out var settings))
            throw new InvalidOperationException($"Resource '{id}' declares no settings in {FileName}.");

        foreach (var setting in settings.EnumerateArray())
            if (Text(setting, "path") == path)
                return Text(setting, "expected");

        throw new InvalidOperationException($"Resource '{id}' does not declare '{path}' in {FileName}.");
    }

    private static ManifestResource Read(JsonElement element, DeployContext context)
    {
        string id = element.GetProperty("id").GetString() ?? string.Empty;

        return new ManifestResource(
            id,
            Resolve(Text(element, "name"), context),
            Text(element, "type"),
            Text(element, "apiVersion"),
            Text(element, "lifetime"),
            ReadSettings(element, context),
            ReadGrants(element, context))
        {
            CostTieOff = Text(element, "costTieOff")
        };
    }

    private static IReadOnlyList<PermanentSetting> ReadSettings(JsonElement element, DeployContext context)
    {
        if (!element.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Array)
            return Array.Empty<PermanentSetting>();

        return settings.EnumerateArray()
            .Select(setting => new PermanentSetting(
                ParseKind(Text(setting, "kind")),
                Text(setting, "path"),
                Resolve(Text(setting, "expected"), context),
                Resolve(Text(setting, "reason"), context))
            {
                // Absent means converge, which is right for Key. Required declares it explicitly,
                // because a value we had to choose is not automatically a value we should impose.
                Converge = !setting.TryGetProperty("converge", out var converge) || converge.ValueKind != JsonValueKind.False,
                AzureDefault = setting.TryGetProperty("azureDefault", out var azureDefault) && azureDefault.ValueKind == JsonValueKind.String
                    ? azureDefault.GetString()
                    : null
            })
            .ToArray();
    }

    private static IReadOnlyList<PermanentGrant> ReadGrants(JsonElement element, DeployContext context)
    {
        if (!element.TryGetProperty("grants", out var grants) || grants.ValueKind != JsonValueKind.Array)
            return Array.Empty<PermanentGrant>();

        return grants.EnumerateArray()
            .Select(grant => new PermanentGrant(
                Text(grant, "principal"),
                Text(grant, "principalForm"),
                Text(grant, "role"),
                Resolve(Text(grant, "scope"), context),
                Text(grant, "grantedBy"),
                Resolve(Text(grant, "reason"), context))
            {
                // Required unless the manifest says otherwise, so a grant asking to be exempt from
                // failing its step has to say so out loud.
                Required = !grant.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.False,

                // ARM unless declared, because ARM is what every applier here does by default and a
                // grant on another plane has to name it to escape the role-assignment sweep.
                Mechanism = grant.TryGetProperty("mechanism", out var mechanism) && mechanism.ValueKind == JsonValueKind.String
                    ? ReadMechanism(mechanism.GetString())
                    : GrantMechanisms.Arm,
                WhenShared = grant.TryGetProperty("whenShared", out var shared)
                    ? new PermanentSharedGrant(Text(shared, "role"), shared.GetProperty("scopes").EnumerateArray().Select(scope => Resolve(scope.GetString()!, context)).ToArray())
                    : null
            })
            .ToArray();
    }

    private static string ReadMechanism(string? value)
        => GrantMechanisms.IsKnown(value ?? string.Empty)
            ? value!
            : throw new InvalidOperationException($"'{value}' is not a grant mechanism. A grant whose plane cannot be read would be applied by whichever applier happened to sweep it up.");

    private static PermanentSettingKind ParseKind(string kind)
        => kind.ToLowerInvariant() switch
        {
            "key" => PermanentSettingKind.Key,
            "guard" => PermanentSettingKind.Guard,
            "immutable" => PermanentSettingKind.Immutable,
            "required" => PermanentSettingKind.Required,
            _ => throw new InvalidOperationException($"'{kind}' is not a setting kind. A setting whose kind cannot be read has no defined behaviour on divergence.")
        };

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    // Turns the tokens in a static file into this deployment's values, so the manifest can hold names composed at runtime.
    private static string Resolve(string value, DeployContext context)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains('{'))
            return value;

        string resolved = value
            .Replace("{parentPrefix}", context.ParentPrefix, StringComparison.Ordinal)
            .Replace("{permanentPrefix}", context.PermanentPrefix, StringComparison.Ordinal)
            .Replace("{appRegistrationPrefix}", context.AppRegistrationPrefix, StringComparison.Ordinal)
            .Replace("{foundryAccountPrefix}", context.FoundryAccountPrefix, StringComparison.Ordinal)
            .Replace("{permanentGroup}", context.PermanentResourceGroupName, StringComparison.Ordinal)
            .Replace("{parentGroup}", context.ParentResourceGroupName, StringComparison.Ordinal)
            .Replace("{foundryProjectName}", context.FoundryProjectName, StringComparison.Ordinal)
            .Replace("{location}", context.Location, StringComparison.Ordinal)
            .Replace("{subscriptionId}", context.SubscriptionId, StringComparison.Ordinal)
            .Replace("{gitHubDeployGroup}", context.GitHubDeployResourceGroupName, StringComparison.Ordinal)
            .Replace("{testCopyCostsActivities}", DeployDataFactoryCostsPipeline.TestCopyActivityNames(context), StringComparison.Ordinal)

            // The Configure tab's values, so the check compares the running resource against what a person chose;
            // each has a default on the context, so none resolves to an empty expectation.
            .Replace("{baselineModel}", context.BaselineModel, StringComparison.Ordinal);

        // No {timestamp} substitution, because nothing timestamped is declared; an entry that uses it is left standing for the correspondence test to name.

        // Left standing when unknown, because an empty string would read as "the administrator should be nobody".
        if (!string.IsNullOrWhiteSpace(context.SignedInUser))
            resolved = resolved.Replace("{signedInUser}", context.SignedInUser, StringComparison.Ordinal);

        // Same rule: an undeclared storage account leaves the token standing rather than resolving to an empty name.
        if (!string.IsNullOrWhiteSpace(context.DeclaredStorageAccountName))
            resolved = resolved.Replace("{storageAccountName}", context.DeclaredStorageAccountName, StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(context.PublisherName))
            resolved = resolved.Replace("{publisherName}", context.PublisherName, StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(context.PublisherEmail))
            resolved = resolved.Replace("{publisherEmail}", context.PublisherEmail, StringComparison.Ordinal);

        // A reference to another entry, resolved to its ARM id so the caller never composes a different one.
        int reference = resolved.IndexOf("{resource:", StringComparison.Ordinal);

        while (reference >= 0)
        {
            int close = resolved.IndexOf('}', reference);

            if (close < 0)
                break;

            string referenced = resolved[(reference + "{resource:".Length)..close];
            resolved = resolved[..reference] + ArmIdOf(referenced, context) + resolved[(close + 1)..];
            reference = resolved.IndexOf("{resource:", StringComparison.Ordinal);
        }

        return resolved;
    }

    // The ARM id of a declared resource, public because a grant scoped "self" needs it to address the assignment.
    public static string ArmIdFor(string id, DeployContext context) => ArmIdOf(id, context);

    private static string ArmIdOf(string id, DeployContext context)
    {
        var element = Document.RootElement.GetProperty("resources")
            .EnumerateArray()
            .FirstOrDefault(resource => resource.TryGetProperty("id", out var value) && value.GetString() == id);

        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Resource '{id}' is referenced but not declared in {FileName}.");

        // What a further test copy uses of the first one's is named and found there.
        if (context.SharesStorage && UnderStorageHome.Contains(id))
            return ArmIdOf(id, context.StorageHome());

        string name = Resolve(Text(element, "name"), context);
        string type = Text(element, "type");

        // Every resource is in the instance's own group, but for the shared parents and what sits under them, which are in theirs, and the identity a
        // copy deploys as, which must live where that copy may not write it. decision-each-test-copy-signs-in-as-itself
        string group = IsUnderParents(type) || id == DeployGitHubDeployIdentity.StepId ? context.ParentResourceGroupName : context.PermanentResourceGroupName;
        return $"/subscriptions/{context.SubscriptionId}/resourceGroups/{group}/providers/{type}/{name}";
    }

    private static readonly HashSet<string> UnderStorageHome = new(StringComparer.Ordinal)
        { "azure-call-handler-storage", "azure-call-handler-network", "azure-call-handler-private-endpoint", "azure-call-handler-private-dns-zone" };

    // The three hourly-billed parents a test instance shares, and everything under them. decision-a-test-instance-shares-prods-billed-parents
    public static bool IsUnderParents(string type)
        => type.StartsWith("Microsoft.ApiManagement/service", StringComparison.OrdinalIgnoreCase)
           || type.StartsWith("Microsoft.EventHub/namespaces", StringComparison.OrdinalIgnoreCase)
           || type.StartsWith("Microsoft.Kusto/clusters", StringComparison.OrdinalIgnoreCase);
}
