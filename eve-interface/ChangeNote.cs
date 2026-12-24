using System;
using System.Linq;
using System.Text.RegularExpressions;
using maas.Deploy;

namespace maas;

// One change as What's New shows it, on the web interface and in the panel by the clock: what changed, who made it, and what it is about; who and
// about are empty when the change does not say.
public sealed record ChangeNote(string Title, string Maker, string About)
{
    // The names a title may open with, read by the web interface's page too, so it holds only what .NET and a browser read alike.
    public const string MakerPattern = @"^(?<maker>(Developer|Tester|Worker) \d+|(Hearth|Interface|Stability|Memory) \d{2}|eve|\p{Lu}\w+ [Mm]anager):\s*";
    private static readonly Regex MakerName = new(MakerPattern, RegexOptions.CultureInvariant);
    private static readonly Regex AboutLine = new(@"^\s*About:\s*(?<about>\w+)\s*$", RegexOptions.CultureInvariant);

    // The title as its merge message leads with it, its maker's name taken off the front.
    public static ChangeNote Read(string title, string? about)
    {
        var maker = MakerName.Match(title);
        string words = title[maker.Length..].Trim();
        // What stood after a name opens the line now; a title that named nobody keeps its first letter, which may be a tool's.
        return new ChangeNote(maker.Success && words.Length > 0 ? char.ToUpperInvariant(words[0]) + words[1..] : words, maas.Data.AgentNames.Current(maker.Groups["maker"].Value), about ?? string.Empty);
    }

    // What a line of a merge message says the change is about, "About: Hardware"; null for any other line, or a word with no icon.
    public static string? AboutOf(string line)
        => AboutLine.Match(line) is { Success: true } said
            ? SubjectIcons.Words.FirstOrDefault(word => word.Equals(said.Groups["about"].Value.Replace("Worker", "Developer", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase))
            : null;

    // The small line beneath the title, its parts that are there: "Developer 4 | 8:32 AM | 1.2026.1224.828".
    public string Detail(string when, string build) => string.Join(" | ", new[] { Maker, when, build }.Where(part => part.Length > 0));
}
