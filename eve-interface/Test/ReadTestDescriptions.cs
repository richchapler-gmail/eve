using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;


namespace maas.Test;

// What each test says it proves: the comment written above it, which the repository's rules ask of every test, keyed "Class.Method" for the Test page's detail pane.
// Read from eve-tests' source as a run starts, so a comment edited since the last build is the one shown.
public static partial class ReadTestDescriptions
{
    public static IReadOnlyDictionary<string, TestMetadata> FromFolder(string testsFolder)
    {
        var found = new Dictionary<string, TestMetadata>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(testsFolder, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(testsFolder, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
                continue;
            foreach (var (key, metadata) in MetadataFromSource(File.ReadAllText(file), relative))
                found.TryAdd(key, metadata);
        }
        return found;
    }

    // What each test's comment says it proves, for the tests that have one.
    public static IReadOnlyDictionary<string, string> FromSource(string source)
        => MetadataFromSource(source, string.Empty).Where(pair => pair.Value.Why.Length > 0).ToDictionary(pair => pair.Key, pair => pair.Value.Why, StringComparer.Ordinal);

    // Each [Fact] or [Theory] under its class and method name: the run of // lines above its attributes as why it exists, its file and line, and
    // for a theory each row's arguments with the case its trailing comment names, so Details can say why a failing test exists.
    public static IReadOnlyDictionary<string, TestMetadata> MetadataFromSource(string source, string file)
    {
        var found = new Dictionary<string, TestMetadata>(StringComparer.Ordinal);
        string[] lines = source.Split('\n');
        // The class a test belongs to is the last one declared one indent out from it, so a helper class nested above a test does not take it over.
        var classAtIndent = new Dictionary<int, string>();

        for (int index = 0; index < lines.Length; index++)
        {
            if (ClassLine().Match(lines[index]) is { Success: true } declared)
                classAtIndent[Indent(lines[index])] = declared.Groups["name"].Value;
            if (!TestAttributeLine().IsMatch(lines[index]))
                continue;
            int attributeIndent = Indent(lines[index]);
            string? owner = classAtIndent.Where(pair => pair.Key < attributeIndent).OrderByDescending(pair => pair.Key).Select(pair => pair.Value).FirstOrDefault();
            if (owner is null)
                continue;

            int above = index - 1;
            while (above >= 0 && lines[above].TrimStart().StartsWith('['))
                above--;
            var comment = new List<string>();
            while (above >= 0 && lines[above].TrimStart().StartsWith("//", StringComparison.Ordinal))
                comment.Insert(0, lines[above--].Trim().TrimStart('/').Trim());

            bool theory = lines[index].Contains("[Theory", StringComparison.Ordinal);
            var rows = new List<TestRow>();
            for (int below = index; below < lines.Length && below < index + 40; below++)
            {
                if (RowLine().Match(lines[below]) is { Success: true } row)
                    rows.Add(new TestRow(row.Groups["arguments"].Value.Trim(), row.Groups["case"].Value.Trim()));
                if (MethodLine().Match(lines[below]) is { Success: true } method)
                {
                    found.TryAdd($"{owner}.{method.Groups["name"].Value}",
                        new TestMetadata(string.Join(" ", comment), file.Replace('\\', '/'), below + 1, theory, rows));
                    index = below;
                    break;
                }
            }
        }
        return found;
    }

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    // The key a case's name is looked up by: its class and its method, without the namespace or a theory row's arguments.
    public static string KeyOf(TestCaseResult result)
    {
        var (className, testName) = result.Parts;
        int arguments = testName.IndexOf('(');
        return $"{className}.{(arguments < 0 ? testName : testName[..arguments])}";
    }

    [GeneratedRegex(@"^\s*(?:(?:public|internal|private|protected|sealed|static|partial|abstract|file)\s+)*class\s+(?<name>\w+)")]
    private static partial Regex ClassLine();

    [GeneratedRegex(@"^\s*\[(Fact|Theory)\b")]
    private static partial Regex TestAttributeLine();

    [GeneratedRegex(@"\b(?:void|Task)\s+(?<name>\w+)\s*\(")]
    private static partial Regex MethodLine();

    [GeneratedRegex(@"^\s*\[(?:InlineData|MemberData)\((?<arguments>.*)\)\]\s*(?://\s*(?<case>.*))?$")]
    private static partial Regex RowLine();
}

// One theory row as written: its arguments, and the case its trailing comment names, empty when it names it in an argument instead.
public sealed record TestRow(string Arguments, string Case);

// What the Test page's Details says of a test besides its result: why it exists, where it is, and for a theory its rows.
public sealed record TestMetadata(string Why, string File, int Line, bool Theory, IReadOnlyList<TestRow> Rows)
{
    // The row a theory case ran: the one each of whose quoted values appears in the case's name, so a row's comment can be shown beside it.
    public TestRow? RowOf(string testName)
    {
        int open = testName.IndexOf('(');
        if (open < 0)
            return null;
        string arguments = testName[open..];
        return Rows.FirstOrDefault(row =>
        {
            var quoted = Regex.Matches(row.Arguments, "\"((?:[^\"\\\\]|\\\\.)*)\"").Select(match => match.Groups[1].Value).Where(value => value.Length > 0).ToArray();
            // A long argument is cut short in the case's name, so its first forty characters are what is looked for.
            return quoted.Length > 0 && quoted.All(value => arguments.Contains(value.Length > 40 ? value[..40] : value, StringComparison.Ordinal));
        });
    }
}

// What a failing test's row in Logs says of it, one labelled line each: why the test exists, the case a theory row covers, where it is
// written, and how it ran.
public static class TestDetail
{
    public static string Facts(TestCaseResult result, TestMetadata? metadata, string duration)
    {
        var lines = new List<string>
        {
            "Why: " + (metadata is { Why.Length: > 0 } ? metadata.Why : "not written yet; no comment above the test says why it exists"),
        };
        if (metadata?.RowOf(result.Parts.TestName) is { Case.Length: > 0 } row)
            lines.Add("Case: " + row.Case);
        if (metadata is not null)
            lines.Add($"Where: {metadata.File}, line {metadata.Line}, " + (metadata.Theory ? $"a theory of {metadata.Rows.Count} rows" : "a fact"));
        lines.Add($"Ran: {result.Outcome} · {duration}");
        return string.Join(Environment.NewLine, lines);
    }
}
