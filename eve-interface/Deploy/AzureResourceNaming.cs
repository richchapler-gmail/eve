using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Records Azure naming rules per resource type, because Azure has no single naming convention and an illegal name should fail here rather than at create time.
// The rules are enforced in one place instead of being re-sanitised or assumed at individual call sites.
public enum AzureResourceKind
{
    ResourceGroup,

    // Key Vault shares the 24-character global-uniqueness budget of storage accounts, which is why its permanent name is not just the prefix plus the type.
    KeyVault,

    DataFactory
}

// One type's constraints come from ARM naming rules rather than memory; AllowsDash is the caller-facing choice and the rest is the legal shape.
public sealed record AzureNamingRule(
    AzureResourceKind Kind,
    int MinLength,
    int MaxLength,
    bool AllowsDash,
    bool LowercaseOnly,
    string Source);

// Each Azure resource is named for its instance's prefix and Microsoft's abbreviation for its type, the Cloud Adoption Framework's list, so the names
// Azure holds globally stay short and are free. decision-azure-resources-are-named-prefix-and-microsofts-abbreviation
public static class AzureResourceCodes
{
    public const string ApiManagement = "apim";
    public const string FunctionApp = "func";
    public const string AppServicePlan = "asp";
    public const string VirtualNetwork = "vnet";
    public const string PrivateEndpoint = "pep";
    public const string KeyVault = "kv";
    // Microsoft's adf with its leading a for Azure dropped, since every resource here is Azure's; eveadf was also taken.
    public const string DataFactory = "df";
    public const string DataExplorerCluster = "dec";
    public const string DataExplorerDatabase = "dedb";
    public const string EventHubsNamespace = "evhns";
    public const string ManagedIdentity = "id";
    public const string CommunicationService = "acs";
    // Microsoft's list has no abbreviation for the mail service that sits beside it.
    public const string EmailCommunicationService = "acsemail";
    public const string ResourceGroup = "rg";
}

public static class AzureResourceNaming
{
    // From Azure's resource-name rules, declared here so a constraint is not rediscovered at create time.
    public static readonly IReadOnlyDictionary<AzureResourceKind, AzureNamingRule> Rules =
        new Dictionary<AzureResourceKind, AzureNamingRule>
        {
            // 1-90, letters, digits, underscores, hyphens, periods, parentheses. Cannot end in a period.
            [AzureResourceKind.ResourceGroup] = new(AzureResourceKind.ResourceGroup, 1, 90, true, false, "Microsoft.Resources/resourcegroups"),

            // KeyVault is 3-24 alphanumerics and hyphens, must start with a letter, must end with a letter or digit, and is globally unique as {name}.vault.azure.net.
            // LowercaseOnly stays false because Azure accepts mixed case here even though this engine uses lowercase by convention.
            [AzureResourceKind.KeyVault] = new(AzureResourceKind.KeyVault, 3, 24, true, false, "Microsoft.KeyVault/vaults"),

            // 3-63, letters, digits and single hyphens between them (^[A-Za-z0-9]+(?:-[A-Za-z0-9]+)*$), and globally unique as a factory name.
            [AzureResourceKind.DataFactory] = new(AzureResourceKind.DataFactory, 3, 63, true, false, "Microsoft.DataFactory/factories")
        };

    public static AzureNamingRule RuleFor(AzureResourceKind kind) => Rules[kind];

    // Builds one legal name from the identifying parts, joined without a separator because that is this engine's current convention across every type here.
    // Sanitising and truncation happen here so illegal or over-length names fail before ARM sees them.
    public static string Compose(AzureResourceKind kind, params string?[] parts)
    {
        AzureNamingRule rule = RuleFor(kind);

        string joined = string.Concat(parts
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim()));

        if (rule.LowercaseOnly)
            joined = joined.ToLowerInvariant();

        if (!rule.AllowsDash)
            joined = new string(joined.Where(char.IsLetterOrDigit).ToArray());

        // Truncation is deliberate: over-length is rejected at create time, which is a worse place
        // to discover it than here. Under-length is a configuration error and is reported as one.
        if (joined.Length > rule.MaxLength)
            joined = joined[..rule.MaxLength];

        if (joined.Length < rule.MinLength)
        {
            throw new InvalidOperationException(
                $"The name '{joined}' is too short for {rule.Source}, which requires at least {rule.MinLength} characters. " +
                "Set a longer prefix in appsettings.json.");
        }

        return joined;
    }

    // Whether a name would be accepted, for tests and for reporting. Deliberately separate from
    // Compose so a name that came from somewhere else can still be checked.
    public static bool IsLegal(AzureResourceKind kind, string name, out string? problem)
    {
        AzureNamingRule rule = RuleFor(kind);

        if (string.IsNullOrWhiteSpace(name))
        {
            problem = "the name is empty";
            return false;
        }

        if (name.Length < rule.MinLength || name.Length > rule.MaxLength)
        {
            problem = $"{rule.Source} requires {rule.MinLength}-{rule.MaxLength} characters; '{name}' is {name.Length}";
            return false;
        }

        if (rule.LowercaseOnly && name.Any(char.IsUpper))
        {
            problem = $"{rule.Source} is lowercase only; '{name}' is not";
            return false;
        }

        if (!rule.AllowsDash && !name.All(char.IsLetterOrDigit))
        {
            problem = $"{rule.Source} accepts alphanumerics only; '{name}' contains something else";
            return false;
        }

        problem = null;
        return true;
    }
}
