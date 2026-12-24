using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;


namespace maas.Deploy;

// A resource that outlives the deployment that created it, the one place prior state may matter, confined to steps that declare DeployTarget.Permanent.
// Nothing here drops and recreates: decision-permanent-resources-are-reported-never-replaced.

// Why a setting is in the checked set. The kind decides what happens when the observed value does
// not match, so it is a rule rather than a label.
public enum PermanentSettingKind
{
    // We deliberately moved this off its Azure default. There is a decision here worth restating on
    // every run, so a difference is converged in place.
    Key,

    // Sits at Azure's default but something we deploy depends on it staying there; checked and never written, since writing it would take ownership of it.
    // The reason names what breaks rather than what needs it, because the failure it prevents is silent.
    Guard,

    // Cannot be changed in place at any price, such as a workspace's region. Always a hard stop.
    Immutable,

    // Azure has no default for this: the value had to be chosen, which is what separates it from Key, and a Key with no declared default is a schema violation.
    // Whether it is written back is declared per entry; a SKU can be recorded and never converged, so a deploy does not undo a person's scaling.
    Required
}

// One checked setting: where to find it, what it must be, and why. The reason has to name a real dependency rather than restate the setting.
public sealed record PermanentSetting(
    PermanentSettingKind Kind,
    string Path,
    string Expected,
    string Reason)
{
    // Key is always convergeable and Required only when the manifest says so; guards and immutables are never written.
    public bool Converge { get; init; } = true;

    // Azure's default, or null where Azure has none. Null on a Key is a schema violation: a Key is
    // defined as a deliberate move off a default, so it must be able to name the default it left.
    public string? AzureDefault { get; init; }

    public bool IsConvergeable => Kind switch
    {
        PermanentSettingKind.Key => true,
        PermanentSettingKind.Required => Converge,
        _ => false
    };

    public override string ToString()
        => $"{Kind.ToString().ToLowerInvariant()} {Path}={Expected} - {Reason}";
}

// One security grant as data, so the security posture can be reviewed; the calls still make the grants.
// PrincipalForm is recorded because one principal can be named by object id or client id, and each plane takes only one.
public sealed record PermanentGrant(
    string Principal,
    string PrincipalForm,
    string Role,
    string Scope,
    string GrantedBy,
    string Reason)
{
    // Whether the step fails when the grant does not land; Optional means the deployment is usable without it, and the grant is still reported.
    public bool Required { get; init; } = true;

    // Which control plane makes this grant, declared rather than inferred from the granting step's name,
    // because one step can make grants on two planes and an inferred mechanism sends a Kusto role to ARM.
    public string Mechanism { get; init; } = GrantMechanisms.Arm;

    // What an instance sharing another's parents is granted in this grant's place, so its app reaches only its own part of them; null when
    // it is granted the same. `decision-the-test-copys-app-reaches-only-its-own-part-of-what-it-shares`
    public PermanentSharedGrant? WhenShared { get; init; }

    public override string ToString()
        => $"{Principal} ({PrincipalForm}) \u2192 {Role} on {Scope} - {Reason}";
}

// The role and scopes a sharing instance holds in place of a grant on a whole shared parent.
public sealed record PermanentSharedGrant(string Role, IReadOnlyList<string> Scopes);

// The planes a grant can be made on. They share no API, no token audience and no role vocabulary.
public static class GrantMechanisms
{
    // An Azure role assignment, PUT on the scope.
    public const string Arm = "arm";

    // A database or table role, granted with a Kusto .add command; scope "self" is the database and "table:{name}" one table.
    public const string Kusto = "kusto";

    // A Data Explorer cluster principal assignment, PUT through ARM, for roles such as AllDatabasesAdmin that span every database.
    public const string DataExplorerCluster = "data-explorer-cluster";

    // An Entra app role on the application registration's service principal, assigned through Microsoft Graph.
    public const string AppRole = "app-role";

    public static bool IsKnown(string mechanism)
        => mechanism is Arm or Kusto or DataExplorerCluster or AppRole;
}

// The four answers a permanent resource can give.
public enum PermanentResourceOutcome
{
    // Not there. Create it: this is what the engine does everywhere else.
    Absent,

    // There, and every checked setting matches. Use it and change nothing.
    PresentAndCorrect,

    // There, and only key settings differ. Converge those in place.
    PresentAndDivergent,

    // There, and something differs that this code will not or cannot write. Fail, and name it.
    // Deploying into it anyway is how a run silently attaches to the wrong resource.
    PresentAndUnconvergeable
}

// One setting that did not match, kept whole so the report can name the value rather than the count.
public sealed record PermanentDivergence(PermanentSetting Setting, string? Observed)
{
    public override string ToString()
        => $"{ListDifference() ?? $"{Setting.Path} is {Describe(Observed)}, expected {Setting.Expected}"} ({Setting.Reason})";

    // What a list has too many of or lacks, said first, since a failure's words are cut short before the end of a long list;
    // null when neither value is a list, or both hold the same names in another order.
    private string? ListDifference()
    {
        const string separator = ", ";

        if (string.IsNullOrWhiteSpace(Observed) || !(Observed.Contains(separator, StringComparison.Ordinal) || Setting.Expected.Contains(separator, StringComparison.Ordinal)))
            return null;

        string[] observed = Observed.Split(separator, StringSplitOptions.TrimEntries);
        string[] expected = Setting.Expected.Split(separator, StringSplitOptions.TrimEntries);
        string[] undeclared = observed.Except(expected, StringComparer.OrdinalIgnoreCase).ToArray();
        string[] missing = expected.Except(observed, StringComparer.OrdinalIgnoreCase).ToArray();

        var parts = new List<string>();

        if (undeclared.Length > 0)
            parts.Add($"has {undeclared.Length} not declared: {string.Join(separator, undeclared)}");

        if (missing.Length > 0)
            parts.Add($"lacks {missing.Length} declared: {string.Join(separator, missing)}");

        return parts.Count == 0 ? null : $"{Setting.Path} {string.Join(" and ", parts)}";
    }

    private static string Describe(string? value)
        => string.IsNullOrWhiteSpace(value) ? "unset" : value;
}

public sealed record PermanentResourceVerdict(
    PermanentResourceOutcome Outcome,
    IReadOnlyList<PermanentDivergence> Divergences)
{
    // Everything that has to be fixed, in one sentence, because a step log line is one line.
    public string Describe()
        => Divergences.Count == 0
            ? Outcome.ToString()
            : string.Join("; ", Divergences.Select(divergence => divergence.ToString()));
}

public static class PermanentResourceCheck
{
    // Order is the safety property: an unconvergeable difference outranks a convergeable one, because half-fixing would leave the run attached to the wrong resource.
    public static PermanentResourceVerdict Evaluate(
        IReadOnlyDictionary<string, string?>? observed,
        IReadOnlyList<PermanentSetting> settings)
    {		if (observed is null)
			return new PermanentResourceVerdict(PermanentResourceOutcome.Absent, Array.Empty<PermanentDivergence>());

        var divergences = settings
            .Select(setting => new
            {
                Setting = setting,
                Observed = observed.TryGetValue(setting.Path, out string? value) ? value : null
            })
            .Where(pair => !Matches(pair.Observed, pair.Setting.Expected))
            .Select(pair => new PermanentDivergence(pair.Setting, pair.Observed))
            .ToArray();

        if (divergences.Length == 0)
            return new PermanentResourceVerdict(PermanentResourceOutcome.PresentAndCorrect, divergences);

        var blocking = divergences.Where(divergence => !divergence.Setting.IsConvergeable).ToArray();

        return blocking.Length > 0
            ? new PermanentResourceVerdict(PermanentResourceOutcome.PresentAndUnconvergeable, blocking)
            : new PermanentResourceVerdict(PermanentResourceOutcome.PresentAndDivergent, divergences);
    }

    // Case-insensitive because ARM is inconsistent about it ("westus3", "True" or "true"), and an exact match would report a difference that is not one.
    private static bool Matches(string? observed, string expected)
        => string.Equals(observed?.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);

    // Returns null for an absent path, because Azure omits a feature nobody has set rather than returning false, and a fresh workspace must not fail its own guard.
    public static string? ReadPath(JsonElement root, string path, string? whenAbsent = null)
    {
        JsonElement current = root;

        foreach (string segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                return whenAbsent;
        }

        return current.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => whenAbsent,
            JsonValueKind.String => current.GetString(),
            _ => current.ToString()
        };
    }

    // The checked set, pipe-concatenated so it reads on one row; a set that needed a table would mean too many decisions were taken.
    public static string Describe(IReadOnlyList<PermanentSetting> settings)
        => settings.Count == 0
            ? "none"
            : string.Join(" | ", settings.Select(setting => setting.ToString()));

    // One line per setting, produced by the comparison itself, so a line claiming a comparison is proof that it ran.
    public static IReadOnlyList<string> Explain(
        IReadOnlyDictionary<string, string?>? observed,
        IReadOnlyList<PermanentSetting> settings)
    {
        if (observed is null)
            return new[] { "nothing to compare: the resource is not there" };

        return settings
            .Select(setting =>
            {
                string? value = observed.TryGetValue(setting.Path, out string? found) ? found : null;
                bool matches = Matches(value, setting.Expected);

                return $"{setting.Path}: observed {Quote(value)} {(matches ? MatchMarker : DifferMarker)} expected {Quote(setting.Expected)} ({setting.Kind.ToString().ToLowerInvariant()})";
            })
            .ToArray();
    }

    // The two markers Explain writes, named so a reader of a line can tell a match from a difference
    // without re-running the comparison: only a difference is a finding worth an ERROR.
    public const string MatchMarker = "==";
    public const string DifferMarker = "!=";

    public static bool Matched(string explainedLine)
        => explainedLine.Contains($" {MatchMarker} ", StringComparison.Ordinal);

    private static string Quote(string? value)
        => value is null ? "absent" : $"\"{value}\"";

    // Evaluates a declared set and writes the result to the deploy log, for resources that carry declarations but have no step of their own to report them.
    // Returns the divergences that can be written, so the caller converges them and this stays a report.
    public static IReadOnlyList<PermanentDivergence> Report(
        string id,
        IReadOnlyDictionary<string, string?> observed,
        DeployContext context,
        IDeployStepLog log)
    {
        var settings = DeployManifest.SettingsFor(id, context);

        log.Detail($"Checking {LogDetail.Plural(settings.Count, "declared setting")} for {id}: {Describe(settings)}");

        var verdict = Evaluate(observed, settings);

        if (verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect)
        {
            log.Detail($"Every checked setting on {id} already matches.");
            return Array.Empty<PermanentDivergence>();
        }

        foreach (var divergence in verdict.Divergences.Where(divergence => !divergence.Setting.IsConvergeable))
            log.Error($"Not converged, and cannot be: {divergence}");

        return verdict.Divergences.Where(divergence => divergence.Setting.IsConvergeable).ToArray();
    }
}
