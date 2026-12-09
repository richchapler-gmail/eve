using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Test;

// What dotnet list package --vulnerable said of every project, read after each Run so a known hole in a package is in Logs every time rather than
// waiting for someone to think of the command. Checked is false when dotnet could not say, offline for one, which is never read as clean.
public sealed record PackageAudit(bool Checked, int Projects, IReadOnlyList<string> Vulnerable, string Problem)
{
    // The Logs line: clean, the holes by name, or why it could not be checked.
    public string Line
        => !Checked ? $"Packages: not checked, {Problem}"
            : Vulnerable.Count == 0 ? $"Packages: no known vulnerabilities in {Projects} project{(Projects == 1 ? "" : "s")}"
            : $"Packages: {Vulnerable.Count} vulnerable: {string.Join(", ", Vulnerable)}";

    // One project's output: a project with none says so, and each vulnerable package is a line that starts "> " under the table's heading.
    public static PackageAudit Read(IEnumerable<string> outputs)
    {
        var vulnerable = new List<string>();
        int projects = 0;
        foreach (string output in outputs)
        {
            string text = output ?? string.Empty;
            bool clean = text.Contains("has no vulnerable packages", StringComparison.OrdinalIgnoreCase);
            bool found = text.Contains("has the following vulnerable packages", StringComparison.OrdinalIgnoreCase);
            if (!clean && !found)
                return new PackageAudit(false, projects, vulnerable, FirstLine(text));
            projects++;
            foreach (string line in text.Split('\n').Select(each => each.Trim()).Where(each => each.StartsWith("> ", StringComparison.Ordinal)))
            {
                string[] columns = line[2..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                // Package, requested, resolved, severity, advisory: the name with what was resolved and how bad.
                string said = columns.Length >= 4 ? $"{columns[0]} {columns[2]} {columns[3]}" : line[2..];
                if (!vulnerable.Contains(said))
                    vulnerable.Add(said);
            }
        }
        return new PackageAudit(true, projects, vulnerable, string.Empty);
    }

    private static string FirstLine(string text)
        => text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "dotnet said nothing";
}
