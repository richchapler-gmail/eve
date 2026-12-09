using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;


namespace maas.Test;

// What `dotnet test` reported, read from its summary line, so the Test page can say how many ran and failed rather than only an exit code.
public sealed partial record TestRunSummary(int Total, int Failed, int Passed, int Skipped)
{
    public string Line => string.Create(CultureInfo.InvariantCulture,
        $"{Passed:N0} of {Total:N0} passed{(Failed > 0 ? $", {Failed:N0} failed" : string.Empty)}{(Skipped > 0 ? $", {Skipped:N0} skipped" : string.Empty)}");

    // The verdict the Test page ends on, in bold: "All tests pass: 2,368 of 2,368", or "3 tests fail: 2,365 of 2,368 pass"
    public string Verdict => Failed == 0 && Total > 0
        ? string.Create(CultureInfo.InvariantCulture, $"All tests pass: {Passed:N0} of {Total:N0}")
        : string.Create(CultureInfo.InvariantCulture, $"{Failed:N0} {(Failed == 1 ? "test fails" : "tests fail")}: {Passed:N0} of {Total:N0} pass");

    // A failing test's row in Logs: its name, then why it exists, where it is and how it ran, then the reason it failed, so the detail pane copies whole.
    public static string FailureLine(TestCaseResult failed, TestMetadata? metadata)
        => string.Join(Environment.NewLine, new[] { "Test failed: " + failed.Name, TestDetail.Facts(failed, metadata, Duration(failed.Duration)), failed.Message.Trim() }
            .Where(part => part.Length > 0));

    public static string Duration(TimeSpan duration) => duration.TotalSeconds >= 1
        ? duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : ((int)Math.Round(duration.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture) + " ms";

    // The Test page's verdict on the footer's line when a run ends: a tick or a cross, then the verdict or why the run stopped.
    public static string Proclamation(bool passed, string line)
        => (passed ? "✓  " : "✗  ") + Capitalized((line ?? string.Empty).Trim());

    // A line starts with a capital unless it starts with a project's name, which is written as the project spells it.
    public static string Capitalized(string line)
        => line.Length == 0 || line.StartsWith("eve-", StringComparison.Ordinal) ? line : char.ToUpperInvariant(line[0]) + line[1..];

    // Null when the output carries no summary, which is a run that stopped before its tests finished.
    // A terminal shows "Test summary: total: …"; captured output shows "Passed!  - Failed: …"; the console logger at normal detail,
    // which the Test page asks for, shows "Total tests: N" with a Passed, Failed and Skipped line under it, each only when not zero.
    public static TestRunSummary? Read(string? output)
    {
        string text = output ?? string.Empty;
        var match = SummaryLine().Match(text);
        if (!match.Success)
            match = CapturedSummaryLine().Match(text);
        if (match.Success)
        {
            int Count(string name) => int.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture);
            return new TestRunSummary(Count("total"), Count("failed"), Count("passed"), Count("skipped"));
        }

        var total = NormalTotalLine().Match(text);
        if (!total.Success)
            return null;
        string after = text[total.Index..];
        int Line(string name)
        {
            var line = Regex.Match(after, $@"^\s*{name}:\s*(\d+)\s*$", RegexOptions.Multiline);
            return line.Success ? int.Parse(line.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }
        return new TestRunSummary(int.Parse(total.Groups["total"].Value, CultureInfo.InvariantCulture), Line("Failed"), Line("Passed"), Line("Skipped"));
    }

    // The counts from the cases themselves, for a run whose output carried no summary in any form the reader knows.
    public static TestRunSummary Of(IReadOnlyCollection<TestCaseResult> cases)
        => new(cases.Count,
            cases.Count(result => result.Outcome == TestCaseOutcome.Failed),
            cases.Count(result => result.Outcome == TestCaseOutcome.Passed),
            cases.Count(result => result.Outcome == TestCaseOutcome.Skipped));

    [GeneratedRegex(@"total:\s*(?<total>\d+),\s*failed:\s*(?<failed>\d+),\s*succeeded:\s*(?<passed>\d+),\s*skipped:\s*(?<skipped>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SummaryLine();

    [GeneratedRegex(@"(?:Passed|Failed)!\s*-\s*Failed:\s*(?<failed>\d+),\s*Passed:\s*(?<passed>\d+),\s*Skipped:\s*(?<skipped>\d+),\s*Total:\s*(?<total>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex CapturedSummaryLine();

    [GeneratedRegex(@"^\s*Total tests:\s*(?<total>\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex NormalTotalLine();
}
