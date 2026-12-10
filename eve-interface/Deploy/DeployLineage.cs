using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace maas.Deploy;

// Which source a deploy step publishes, followed as lineage, so a step whose source and settings are what it last deployed is not run again.
// eve-documentation/DECISIONS.md#decision-a-deploy-step-runs-only-when-its-lineage-changed
public static class DeployLineage
{
    public enum Source
    {
        // The function app's code and every file it links.
        FunctionApp,

        // Data Explorer and the Data Factory, whose commands are written in eve-interface/Data as well as in Deploy.
        DataExplorer,

        // Every other Azure resource, declared in eve-interface/Deploy.
        Azure,

        // Run every time: the desktop package answers from its own record in a moment.
        Always,
    }

    public const string FunctionAppCodeStepId = "azure-call-handler-code";
    public const string DesktopPackageStepId = "eve-desktop-package";

    // Drift outside the source, a resource changed by hand, is caught by running every step at least this often.
    public static readonly TimeSpan FullRunEvery = TimeSpan.FromDays(7);

    public static Source Of(string stepId)
        => stepId switch
        {
            FunctionAppCodeStepId => Source.FunctionApp,
            DesktopPackageStepId => Source.Always,
            _ when stepId.StartsWith("data-explorer-", StringComparison.Ordinal) || stepId.StartsWith("data-factory-", StringComparison.Ordinal) => Source.DataExplorer,
            _ => Source.Azure,
        };

    public static string SettingKey(string stepId) => "Deploy.Lineage." + stepId;

    // A step that says exactly what it publishes follows that text alone, with the declared settings. Any other Azure or Data Explorer step
    // follows the templates, its own class's file and, for Data Explorer, eve-interface/Data, so an edit to another step's code reruns only that step.
    public static string? For(string stepId, string? publishes, Fingerprints? fingerprints, string? workType = null)
    {
        if (fingerprints is null || Of(stepId) == Source.Always)
            return null;
        if (publishes is not null)
            return Hash(publishes) + "-" + fingerprints.Settings;
        if (Of(stepId) == Source.FunctionApp || workType is null || !fingerprints.DeployFiles.TryGetValue(workType + ".cs", out string? own))
            return fingerprints.For(stepId);
        return Of(stepId) == Source.DataExplorer
            ? $"{fingerprints.Templates}-{own}-{fingerprints.Data}-{fingerprints.Settings}"
            : $"{fingerprints.Templates}-{own}-{fingerprints.Settings}";
    }

    // What a step's lineage is now: its source's fingerprint with the declared settings, or null when it always runs.
    public sealed record Fingerprints(string FunctionApp, string DataExplorer, string Azure, string Settings)
    {
        // Everything in eve-interface/Deploy that is not code, the ARM templates, the KQL schema and the manifest.
        public string Templates { get; init; } = string.Empty;

        public string Data { get; init; } = string.Empty;

        // Each code file in eve-interface/Deploy by name, so a step follows its own class's file.
        public IReadOnlyDictionary<string, string> DeployFiles { get; init; } = new Dictionary<string, string>();

        public string? For(string stepId)
            => Of(stepId) switch
            {
                Source.FunctionApp => FunctionApp,
                Source.DataExplorer => DataExplorer,
                Source.Azure => Azure,
                _ => null,
            };
    }

    public static Fingerprints Read(string root)
    {
        string settings = Hash(Contents(Path.Combine(root, "appsettings.json")) + "\n" + Contents(Path.Combine(root, "appsettings.local.json")));
        string deploy = SourceFingerprint.Short(Path.Combine(root, "eve-interface", "Deploy"), SourceFingerprint.BuildOutputDirectories);
        string data = SourceFingerprint.Short(Path.Combine(root, "eve-interface", "Data"), SourceFingerprint.BuildOutputDirectories);
        string functions = SourceFingerprint.ShortOfProject(Path.Combine(root, "eve-functions", "eve-functions.csproj"), SourceFingerprint.BuildOutputDirectories);
        string folder = Path.Combine(root, "eve-interface", "Deploy");
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        string templates = Hash(string.Concat(files.Where(path => !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetFileName(path) + "\n" + File.ReadAllText(path) + "\n")));
        var code = files.Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(path => Path.GetFileName(path), path => Hash(File.ReadAllText(path)), StringComparer.Ordinal);
        return new Fingerprints($"{functions}-{settings}", $"{deploy}-{data}-{settings}", $"{deploy}-{settings}", settings)
        {
            Templates = templates,
            Data = data,
            DeployFiles = code,
        };
    }

    // Null outside the repository or when the source cannot be read, so nothing is skipped on a guess.
    public static Fingerprints? Read()
    {
        string? root = RepositoryFolder.FindUpward("eve.slnx");
        if (root is null)
            return null;
        try
        {
            return Read(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException)
        {
            return null;
        }
    }

    // How a fingerprint is measured. Raised whenever DeployLineage measures differently, so a record made the old way is checked against Azure
    // once rather than read as a change: lineage holds across builds that change only how it is counted.
    public const string Format = "2";

    // What a step records once it has run and been confirmed.
    public static string Record(string fingerprint, DateTimeOffset at)
        => Format + "|" + fingerprint + "|" + at.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);

    // A record made before this way of measuring: the step is probed first, and if Azure already matches it is recorded anew and not run.
    public static bool MeasuredOtherwise(string? recorded)
        => !string.IsNullOrEmpty(recorded) && !recorded.StartsWith(Format + "|", StringComparison.Ordinal);

    // When the step last ran on this same lineage, if it did within FullRunEvery; null means it runs.
    public static DateTimeOffset? UnchangedSince(string? recorded, string? current, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(recorded) || string.IsNullOrEmpty(current) || MeasuredOtherwise(recorded))
            return null;
        recorded = recorded[(Format.Length + 1)..];
        int bar = recorded.LastIndexOf('|');
        if (bar <= 0 || !string.Equals(recorded[..bar], current, StringComparison.Ordinal))
            return null;
        if (!DateTimeOffset.TryParse(recorded[(bar + 1)..], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            return null;
        return now - at < FullRunEvery && at <= now ? at : null;
    }

    private static string Contents(string path) => File.Exists(path) ? File.ReadAllText(path) : string.Empty;

    private static string Hash(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..SourceFingerprint.TagLength].ToLowerInvariant();
}
