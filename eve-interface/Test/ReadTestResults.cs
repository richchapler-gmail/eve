using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;


namespace maas.Test;

// Every case from dotnet test's results file (its trx logger), so the test report names each failure rather than only the summary line's counts.
public static partial class ReadTestResults
{
    private static readonly XNamespace TrxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    // Failed first, then skipped, then passed, each by name, so what needs looking at is on the first page.
    public static IReadOnlyList<TestCaseResult> Read(string? trx)
    {
        if (string.IsNullOrWhiteSpace(trx))
            return [];

        XDocument document;
        try
        {
            document = XDocument.Parse(trx);
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }

        return document.Descendants(TrxNamespace + "UnitTestResult")
            .Select(result => new TestCaseResult(
                (string?)result.Attribute("testName") ?? string.Empty,
                OutcomeOf((string?)result.Attribute("outcome")),
                TimeSpan.TryParse((string?)result.Attribute("duration"), CultureInfo.InvariantCulture, out var duration) ? duration : TimeSpan.Zero,
                MessageOf(result)))
            .OrderBy(result => result.Outcome)
            .ThenBy(result => result.Name, StringComparer.Ordinal)
            .ToArray();
    }

    // One case as dotnet's console logger prints it when it finishes, "  Passed maas.Tests.A.B [3 ms]", so the page can list it before the results file exists.
    // Null for every other line; a duration it cannot read, such as "< 1 ms", is zero.
    public static TestCaseResult? ReadConsoleLine(string? line)
    {
        var match = ConsoleResultLine().Match(line ?? string.Empty);
        if (!match.Success)
            return null;

        TestCaseOutcome outcome = match.Groups["outcome"].Value switch
        {
            "Passed" => TestCaseOutcome.Passed,
            "Skipped" => TestCaseOutcome.Skipped,
            _ => TestCaseOutcome.Failed
        };
        return new TestCaseResult(match.Groups["name"].Value, outcome, ConsoleDuration(match.Groups["duration"].Value), string.Empty);
    }

    private static TimeSpan ConsoleDuration(string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var total = TimeSpan.Zero;
        for (int index = 0; index + 1 < parts.Length; index += 2)
        {
            if (!double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double amount))
                return TimeSpan.Zero;
            total += parts[index + 1] switch
            {
                "ms" => TimeSpan.FromMilliseconds(amount),
                "s" => TimeSpan.FromSeconds(amount),
                "m" => TimeSpan.FromMinutes(amount),
                "h" => TimeSpan.FromHours(amount),
                _ => TimeSpan.Zero
            };
        }
        return total;
    }

    [GeneratedRegex(@"^\s+(?<outcome>Passed|Failed|Skipped)\s+(?<name>\S.*?)\s+\[(?<duration>[^\]]*)\]\s*$")]
    private static partial Regex ConsoleResultLine();

    private static TestCaseOutcome OutcomeOf(string? outcome) => outcome switch
    {
        "Passed" => TestCaseOutcome.Passed,
        "NotExecuted" or "Inconclusive" or "Skipped" => TestCaseOutcome.Skipped,
        _ => TestCaseOutcome.Failed
    };

    private static string MessageOf(XElement result)
    {
        var error = result.Element(TrxNamespace + "Output")?.Element(TrxNamespace + "ErrorInfo");
        string message = error?.Element(TrxNamespace + "Message")?.Value.Trim() ?? string.Empty;
        string stack = error?.Element(TrxNamespace + "StackTrace")?.Value.Trim() ?? string.Empty;
        return stack.Length == 0 ? message : message.Length == 0 ? stack : message + Environment.NewLine + stack;
    }
}

// Declared in the order the page lists them: what failed first.
public enum TestCaseOutcome
{
    Failed,
    Skipped,
    Passed
}

// One test case as the run reported it: its full name with any theory row's arguments, how it came out, how long it took, and why it failed.
public sealed record TestCaseResult(string Name, TestCaseOutcome Outcome, TimeSpan Duration, string Message)
{
    // The class without its namespace, and the method with any theory row's arguments, split at the last dot before the arguments.
    public (string ClassName, string TestName) Parts
    {
        get
        {
            int arguments = Name.IndexOf('(');
            string method = arguments < 0 ? Name : Name[..arguments];
            int dot = method.LastIndexOf('.');
            if (dot < 0)
                return (string.Empty, Name);
            string owner = method[..dot];
            return (owner[(owner.LastIndexOf('.') + 1)..], Name[(dot + 1)..]);
        }
    }
}
