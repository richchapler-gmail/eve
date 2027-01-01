using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using maas.Data;
using maas.Deploy;

namespace maas;

// One change as What's New shows it, on the web interface and in the panel by the clock: the few words of its title, who made it, and the category that
// leads them; maker and about are empty when the change does not say.
public sealed record ChangeNote(string Title, string Maker, string About)
{
    // What the change does for the person, the line beneath its title; empty for one whose title is still that sentence.
    public string Sentence { get; init; } = string.Empty;

    // The names a title may open with, read by the web interface's page too, so it holds only what .NET and a browser read alike.
    public const string MakerPattern = @"^(?<maker>(Developer|Tester|Worker) \d+|(Hearth|Interface|Stability|Memory) \d{2}|eve|\p{Lu}\w+ [Mm]anager):\s*";
    private static readonly Regex MakerName = new(MakerPattern, RegexOptions.CultureInvariant);
    private static readonly Regex MakerLine = new(@"^\s*By:\s*(?<maker>\S.*?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex AboutLine = new(@"^\s*About:\s*(?<about>\w[\w' ]*?)\s*$", RegexOptions.CultureInvariant);

    // What stands beneath a title and is no sentence: a commit in a squashed list, or a line that names something, "Joined-change: 1".
    private static readonly Regex NotASentence = new(@"^(\*\s|[A-Z][\w-]*:\s)", RegexOptions.CultureInvariant);

    // A merge message's title and the lines beneath it. A title names its category itself, or an older one's is what a line said, the last that does.
    public static ChangeNote Read(string title, IReadOnlyList<string> beneath)
    {
        var maker = MakerName.Match(title);
        var (header, words) = ShortTitle.Read(title[maker.Length..]);
        string named = maker.Success ? maker.Groups["maker"].Value : beneath.Select(line => MakerLine.Match(line)).FirstOrDefault(line => line.Success)?.Groups["maker"].Value ?? string.Empty;
        string about = header.Length > 0 ? header : beneath.Select(AboutOf).LastOrDefault(word => word is not null) ?? OfMaker(named);
        // What stood after a name opens the line now; a title that named nobody keeps its first letter, which may be a tool's.
        return new ChangeNote(maker.Success && words.Length > 0 ? char.ToUpperInvariant(words[0]) + words[1..] : words, AgentNames.Current(named), about)
        {
            Sentence = header.Length > 0 && beneath.Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) is { } first && !NotASentence.IsMatch(first) ? first.Replace("**", string.Empty, StringComparison.Ordinal) : string.Empty,
        };
    }

    // The same change as another of its commits tells it: what this one leaves out, taken from there.
    public ChangeNote FilledFrom(ChangeNote other) => this with
    {
        Maker = Maker.Length > 0 ? Maker : other.Maker,
        About = About.Length > 0 ? About : other.About,
        Sentence = Sentence.Length > 0 ? Sentence : other.Sentence,
    };

    // What a change is about where neither its title nor its message says: the team's own subject, or the manager's; nothing for a developer or eve.
    private static string OfMaker(string maker)
        => maker.Split(' ')[0] switch
        {
            "Hearth" => "Hardware",
            "Stability" => "DevOps",
            var first => maker.Length > first.Length && !AgentNames.IsNumbered(maker) && SubjectIcons.Words.Contains(first, StringComparer.Ordinal) ? first : string.Empty,
        };

    // What a line of a merge message says the change is about, "About: Hardware"; null for any other line, or a word not on the list.
    public static string? AboutOf(string line)
        => AboutLine.Match(line) is { Success: true } said
            ? SubjectIcons.Words.FirstOrDefault(word => word.Equals(said.Groups["about"].Value.Replace("Worker", "Developer", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase))
            : null;

    // The small line beneath the title, its parts that are there: "Developer 4 | 8:32 AM | 1.2026.1224.828".
    public string Detail(string when, string build) => string.Join(" | ", new[] { Maker, when, build }.Where(part => part.Length > 0));
}
