using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;


namespace maas.Deploy;

// What a directory of source hashes to, so a step can tell the same code from different code: eve-documentation/DECISIONS.md#decision-one-source-fingerprint-decides-whether-a-step-rebuilds.
// It hashes contents and paths in a fixed ordinal order and no file times, so a fresh clone does not rebuild.
internal static class SourceFingerprint
{
    // Never carried into an image or a package: they are the output of the last build, they differ
    // between machines, and hashing them would mean no two machines ever agreed about anything.
    public static readonly string[] BuildOutputDirectories = ["bin", "obj"];

    public const int TagLength = 12;

    // The full hex digest of everything under root, minus the excluded directory names at any depth.
    public static string Of(string root, IReadOnlyCollection<string>? excludedDirectories = null)
    {
        var excluded = new HashSet<string>(
            excludedDirectories ?? Array.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        return Hash(Enumerate(new DirectoryInfo(root), root, excluded));
    }

    // A project's own folder plus every file its project file compiles from outside it, so an edit to linked shared source republishes.
    // Paths are keyed from the folder above the project, which for eve-functions is the repository root that both halves sit under.
    public static string OfProject(string projectFile, IReadOnlyCollection<string>? excludedDirectories = null)
    {
        var excluded = new HashSet<string>(
            excludedDirectories ?? Array.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        string root = Path.GetDirectoryName(projectDirectory) ?? projectDirectory;

        var own = Enumerate(new DirectoryInfo(projectDirectory), root, excluded);
        var linked = LinkedCompileFiles(projectFile)
            .Select(full => (Path.GetRelativePath(root, full).Replace('\\', '/'), full));

        return Hash(own.Concat(linked));
    }

    public static string ShortOfProject(string projectFile, IReadOnlyCollection<string>? excludedDirectories = null)
        => OfProject(projectFile, excludedDirectories)[..TagLength];

    // Every file a project's Compile items name outside its own folder, after their Exclude; one wildcard is allowed, in the file name, as MSBuild's *.cs is.
    // A linked path that matches nothing is an error, because a fingerprint that silently skips shared source is the defect this exists to close.
    public static IReadOnlyList<string> LinkedCompileFiles(string projectFile)
    {
        string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        var document = XDocument.Load(projectFile);

        var included = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var item in document.Descendants().Where(element => element.Name.LocalName == "Compile"))
        {
            string? include = item.Attribute("Include")?.Value;

            if (string.IsNullOrWhiteSpace(include))
                continue;

            var excludedFiles = new HashSet<string>(
                Expand(projectDirectory, item.Attribute("Exclude")?.Value, requireMatch: false),
                StringComparer.Ordinal);

            foreach (string file in Expand(projectDirectory, include, requireMatch: true))
            {
                if (!excludedFiles.Contains(file) && !IsUnder(file, projectDirectory))
                    included.Add(file);
            }
        }

        return included.ToArray();
    }

    private static IEnumerable<string> Expand(string projectDirectory, string? patterns, bool requireMatch)
    {
        if (string.IsNullOrWhiteSpace(patterns))
            yield break;

        foreach (string pattern in patterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string declared = pattern.Replace('\\', '/');
            string full = Path.GetFullPath(Path.Combine(projectDirectory, declared));
            string directory = Path.GetDirectoryName(full)!;
            string name = Path.GetFileName(full);

            if (directory.IndexOfAny(['*', '?']) >= 0)
                throw new InvalidOperationException($"{pattern} has a wildcard in its folder, which this fingerprint does not expand, so linked source would go unhashed.");

            string[] matches = name.IndexOfAny(['*', '?']) >= 0
                ? Directory.Exists(directory) ? Directory.GetFiles(directory, name) : []
                : File.Exists(full) ? [full] : [];

            if (requireMatch && matches.Length == 0)
                throw new InvalidOperationException($"{pattern} matches no file, so the project would not build and its fingerprint would leave that source out.");

            foreach (string match in matches)
                yield return Path.GetFullPath(match);
        }
    }

    private static bool IsUnder(string file, string directory)
    {
        string relative = Path.GetRelativePath(directory, file);
        return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static string Hash(IEnumerable<(string Relative, string Full)> entries)
    {
        var files = entries
            .OrderBy(entry => entry.Relative, StringComparer.Ordinal)
            .ToArray();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (var (relative, full) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(relative));
            hash.AppendData([0]);
            hash.AppendData(File.ReadAllBytes(full));
            hash.AppendData([0]);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    // The short form, for tags and deployment messages.
    public static string Short(string root, IReadOnlyCollection<string>? excludedDirectories = null)
        => Of(root, excludedDirectories)[..TagLength];

    private static IEnumerable<(string Relative, string Full)> Enumerate(
        DirectoryInfo directory,
        string root,
        HashSet<string> excluded)
    {
        foreach (var file in directory.GetFiles())
            yield return (Path.GetRelativePath(root, file.FullName).Replace('\\', '/'), file.FullName);

        foreach (var child in directory.GetDirectories())
        {
            if (excluded.Contains(child.Name))
                continue;

            foreach (var entry in Enumerate(child, root, excluded))
                yield return entry;
        }
    }
}
