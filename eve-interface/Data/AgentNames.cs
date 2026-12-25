using System.Globalization;
using System.Text.RegularExpressions;

namespace maas.Data;

// The names of eve's own that build and try what she becomes: Developer 1, Tester 1 and the Developer Manager. A developer was called a worker first, so
// every name is read both ways and given as it is now. decision-workers-are-called-developers-and-both-names-are-read
public static class AgentNames
{
    // Kusto, .NET and the page read these alike, so they hold only what all three share.
    public const string NumberedPattern = "(Developer|Tester|Worker) [1-9][0-9]?";
    // One who judges one thing and fixes nothing: a manager, or one called by what it does, as Devil's Advocate and Query Optimizer are.
    public const string ManagerPattern = "(?:[A-Z][A-Za-z']* )+(?:Manager|Advocate|Optimizer|Expert)";
    public const string ForThemPattern = "For the (developers|workers):";

    public const string Developers = "Developers";
    public const string Testers = "Testers";

    private static readonly Regex Numbered = new($"^{NumberedPattern}$", RegexOptions.CultureInvariant);
    private const string FormerPattern = @"\bWorker ([1-9][0-9]?|[Mm]anager)\b";
    private static readonly Regex Former = new(FormerPattern, RegexOptions.CultureInvariant);
    private static readonly Regex ForThem = new(ForThemPattern, RegexOptions.CultureInvariant);

    public static bool IsNumbered(string name) => Numbered.IsMatch(name);

    // Every name in a text as it is now, "Worker 3: a fix" as "Developer 3: a fix"; a worker with no number, and any other word, stays as written.
    public static string Current(string text) => text == "Workers" ? Developers : Former.Replace(text, "Developer $1");

    // The same renaming in Kusto, for a column compared with what a save has since stored under the names of now.
    public static string CurrentIn(string column) => $"replace_regex({column}, @'{FormerPattern}', @'Developer \\1')";

    // The name a row may still hold for one that is called Developer now, or null when it never had another.
    public static string? Earlier(string name)
        => name.StartsWith("Developer ", System.StringComparison.Ordinal) ? string.Create(CultureInfo.InvariantCulture, $"Worker {name["Developer ".Length..]}") : null;

    // The instructions a numbered one shares with the others of its kind; null for a manager, who shares none.
    public static string? GroupOf(string name)
        => !IsNumbered(name) ? null : Current(name).StartsWith("Tester ", System.StringComparison.Ordinal) ? Testers : Developers;

    // An item's words for the person, without what follows for whoever builds it.
    public static string ForThePerson(string description) => ForThem.Split(description, 2)[0].Trim();
}
