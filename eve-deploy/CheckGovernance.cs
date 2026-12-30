using maas.Test;

namespace maas.DeployFromGitHub;

// The governance audits read before a change can go live, and before a worker pushes it, since the repository is public and main's own reading
// comes too late to stop anything: decision-every-run-audits-governance-beside-the-tests
public static class CheckGovernance
{
    public static int Run()
    {
        string root = ReleaseNotes.Root() ?? Directory.GetCurrentDirectory();
        var (passed, lines) = Verdict(GovernanceAudit.Audit(root, TestReport.TrackedFiles(root), []));
        foreach (string line in lines)
            Console.WriteLine(line);
        return passed ? 0 : 1;
    }

    // Each category's line, then every finding of it, since whoever mends them needs them all. Nothing read is no verdict, so it does not pass.
    public static (bool Passed, IReadOnlyList<string> Lines) Verdict(IReadOnlyList<GovernanceResult> results)
    {
        if (results.Sum(result => result.FilesRead) == 0)
            return (false, ["governance: not checked, no tracked file could be read"]);
        var lines = results.SelectMany(result => result.Clean
            ? [result.Line]
            : result.Findings.Select(finding => $"{result.Category}: {finding.Where} {finding.What}").Prepend($"{result.Category}: {result.Findings.Count} found"));
        return (results.All(result => result.Clean), lines.ToArray());
    }
}
