using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace maas.Deploy;

// Where the repository's files are found: above the running binary, as a build inside the clone always has them, then the working directory,
// then the folder this build was made from, the only way an installed package, under WindowsApps with no clone above it, finds its repository.
public static class RepositoryFolder
{
    public const string BuiltFromKey = "RepositoryFolder";

    public static IReadOnlyList<string> SearchStarts()
        => SearchStarts(AppContext.BaseDirectory, Environment.CurrentDirectory, BuiltFrom(typeof(RepositoryFolder).Assembly));

    // In that order and each once; a blank start is no start.
    public static IReadOnlyList<string> SearchStarts(string? baseDirectory, string? currentDirectory, string? builtFrom)
    {
        var starts = new List<string>();

        foreach (string? start in new[] { baseDirectory, currentDirectory, builtFrom })
        {
            if (!string.IsNullOrWhiteSpace(start) && !starts.Contains(start, StringComparer.OrdinalIgnoreCase))
                starts.Add(start);
        }

        return starts;
    }

    // Stamped by eve-interface.csproj and eve-deploy.csproj; null in an assembly that was not, as eve-tests, which runs inside the clone anyway.
    public static string? BuiltFrom(Assembly assembly)
        => assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == BuiltFromKey)?.Value is { Length: > 0 } folder
            ? folder
            : null;

    // The first directory, walking up from each start in turn, that holds relativePath; null when none does.
    public static string? FindUpward(string relativePath) => FindUpward(SearchStarts(), relativePath);

    public static string? FindUpward(IEnumerable<string> starts, string relativePath)
    {
        foreach (string start in starts)
        {
            var directory = new DirectoryInfo(start);

            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, relativePath)))
                    return directory.FullName;

                directory = directory.Parent;
            }
        }

        return null;
    }

    // For a failure message: where the search looked, in plain words.
    public static string Searched() => string.Join(", ", SearchStarts());
}
