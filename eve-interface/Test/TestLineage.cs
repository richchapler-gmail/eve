using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

using maas.Deploy;

namespace maas.Test;

// Which test classes a change reaches, followed as lineage from the files that changed since the last run that passed, so Run tests what changed.
// eve-documentation/DECISIONS.md#decision-run-tests-only-the-classes-a-change-reaches
public static class TestLineage
{
    // Drift a file-by-file reading cannot see, a test that breaks through a type it never names, is caught by running everything at least this often.
    public static readonly TimeSpan FullRunEvery = TimeSpan.FromDays(1);

    // Past this share of the test files, the filter saves little and the whole suite runs.
    public const double MostShareFiltered = 0.6;

    public sealed record Record(DateTimeOffset FullRunAt, IReadOnlyDictionary<string, string> Files);

    // Every file the suite compiles, its own and those it links, keyed by repository path, each with the hash of its contents.
    public static IReadOnlyDictionary<string, string> Manifest(string root)
    {
        string project = Path.Combine(root, "eve-tests", "eve-tests.csproj");
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string full in Directory.EnumerateFiles(Path.Combine(root, "eve-tests"), "*", SearchOption.AllDirectories)
                     .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => SourceFingerprint.BuildOutputDirectories.Contains(part, StringComparer.OrdinalIgnoreCase)))
                     .Concat(SourceFingerprint.LinkedCompileFiles(project)))
            files[Path.GetRelativePath(root, full).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full)));
        return files;
    }

    // The test classes to run, or null for every one: nothing recorded, a full run due, a project or non-code file changed, or too much reached.
    // testFiles maps each test file's path to its text.
    public static IReadOnlyList<string>? ClassesToRun(Record? last, IReadOnlyDictionary<string, string> now, IReadOnlyDictionary<string, string> testFiles, DateTimeOffset at)
    {
        if (last is null || at - last.FullRunAt >= FullRunEvery)
            return null;
        var changed = now.Keys.Union(last.Files.Keys)
            .Where(path => !now.TryGetValue(path, out string? hash) || !last.Files.TryGetValue(path, out string? was) || hash != was)
            .ToArray();
        if (changed.Any(path => !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            return null;

        // A changed source file reaches every test file that names the type it is named for; a changed test file reaches itself.
        var names = changed.Where(path => !path.StartsWith("eve-tests/", StringComparison.Ordinal))
            .Select(path => Path.GetFileNameWithoutExtension(path)).Distinct(StringComparer.Ordinal).ToArray();
        var reached = testFiles
            .Where(file => changed.Contains(file.Key, StringComparer.Ordinal)
                || names.Any(name => Regex.IsMatch(file.Value, $@"\b{Regex.Escape(name)}\b")))
            .ToArray();
        if (testFiles.Count == 0 || reached.Length > testFiles.Count * MostShareFiltered)
            return null;
        return reached.SelectMany(file => ClassesIn(file.Value)).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    // vstest's filter for the chosen classes beside the category every run leaves out; the whole suite when none are chosen.
    public static string Filter(IReadOnlyList<string>? classes)
        => classes is null ? "Category!=analyze"
            : classes.Count == 0 ? "Category!=analyze&FullyQualifiedName=none"
            : $"Category!=analyze&({string.Join("|", classes.Select(name => $"FullyQualifiedName~.{name}."))})";

    public static IEnumerable<string> ClassesIn(string text)
        => Regex.Matches(text, @"\bclass\s+([A-Z]\w*)").Select(match => match.Groups[1].Value);

    // NuGet's advisories change by the day and a package by a project file, so the audit is asked again only when one of them has.
    public static readonly TimeSpan PackageAuditEvery = TimeSpan.FromDays(1);

    public sealed record PackageAuditRecord(string Projects, DateTimeOffset At, PackageAudit Audit);

    // The last audit when the project files are the same and it is under a day old and was checked; null asks NuGet again.
    public static PackageAudit? PackageAuditStillGood(PackageAuditRecord? last, string projects, DateTimeOffset at)
        => last is { Audit.Checked: true } && last.Projects == projects && at - last.At < PackageAuditEvery && last.At <= at ? last.Audit : null;

    public static string ProjectsFingerprint(string root, IEnumerable<string> projects)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Concat(projects.Select(project =>
            project + "\n" + (File.Exists(Path.Combine(root, project)) ? File.ReadAllText(Path.Combine(root, project)) : string.Empty) + "\n")))));

    public static string PackageAuditPath()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "maas", "package-audit.json");

    public static PackageAuditRecord? ReadPackageAudit(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<PackageAuditRecord>(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void WritePackageAudit(string path, PackageAuditRecord record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(record));
    }

    public static string RecordPath()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "maas", "test-lineage.json");

    public static Record? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Record>(File.ReadAllText(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Write(string path, Record record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(record));
    }
}
