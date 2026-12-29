using System.Diagnostics;
using System.Xml.Linq;
using maas.Data;
using maas.Diagnostics;
using maas.Test;

namespace maas.DeployFromGitHub;

// GitHub's test run on main, written to Logs as the desktop's Run wrote it, so the web's Logs shows every merge's verdict, each failure and the
// governance audits under Type test without the desktop: decision-every-run-audits-governance-beside-the-tests
public static class TestReport
{
    public static async Task<int> RunAsync(string resultsFolder)
    {
        string root = ReleaseNotes.Root() ?? Directory.GetCurrentDirectory();
        var rows = new List<LogEntry>();
        rows.AddRange(TestRows(Directory.Exists(resultsFolder) ? Directory.GetFiles(resultsFolder, "*.trx").Select(File.ReadAllText) : []));
        rows.Add(PackageRow(PackageAudit.Read(Projects(File.ReadAllText(Path.Combine(root, "eve.slnx"))).Select(project => Run(root, "dotnet", "list", project, "package", "--vulnerable", "--include-transitive")))));
        // The owner's private values live in an untracked file GitHub never has, so here the audits read for the patterns alone.
        foreach (var category in GovernanceAudit.Audit(root, TrackedFiles(root), []))
            rows.Add(Entry(category.Clean ? "INFO" : "ERROR", category.Line));
        foreach (var row in rows)
            Console.WriteLine($"{row.Level} {row.Message.Split('\n')[0]}");

        var credential = DeployAll.Credential(DeployAll.Required("AZURE_TENANT_ID"));
        var (context, _) = await DeployAll.ContextAsync(credential, DeployAll.Required("AZURE_TENANT_ID"), DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        await DeployAll.SendToLogsAsync(credential, context, rows);
        return 0;
    }

    // Names as they are, since git quotes one with an accent in it and the audit would then find no such file.
    public static IReadOnlyList<string> TrackedFiles(string root)
        => Run(root, "git", "-c", "core.quotePath=false", "ls-files").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Every project the solution builds, so one added to it is audited without being named again; one it never builds has no packages to read.
    public static IReadOnlyList<string> Projects(string solution)
        => XDocument.Parse(solution).Descendants("Project")
            .Where(project => !project.Elements("Build").Any(build => (string?)build.Attribute("Solution") == "*|*" && (string?)build.Attribute("Project") == "false"))
            .Select(project => (string?)project.Attribute("Path") ?? string.Empty)
            .Where(path => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    // The verdict, then each failure whole; no results at all is a build that did not compile, said as such.
    public static IReadOnlyList<LogEntry> TestRows(IEnumerable<string> trxFiles)
    {
        var cases = trxFiles.SelectMany(ReadTestResults.Read).ToArray();
        if (cases.Length == 0)
            return [Entry("ERROR", "Test: no results, so the build or the run failed on GitHub")];
        var summary = TestRunSummary.Of(cases);
        bool passed = summary.Failed == 0;
        var rows = new List<LogEntry> { Entry(passed ? "INFO" : "ERROR", TestRunSummary.Proclamation(passed, summary.Line + " on GitHub")) };
        rows.AddRange(cases.Where(result => result.Outcome == TestCaseOutcome.Failed).Select(failed => Entry("ERROR", TestRunSummary.FailureLine(failed, null))));
        return rows;
    }

    private static LogEntry PackageRow(PackageAudit packages)
        => Entry(!packages.Checked ? "WARN" : packages.Vulnerable.Count > 0 ? "ERROR" : "INFO", packages.Line);

    private static LogEntry Entry(string level, string message)
        => new(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("n"), level, message, LogTypes.Test, Source: "github");

    private static string Run(string folder, string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null)
                return string.Empty;
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }
}
