using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The text sent to the Instructions table and the reading of what comes back. Append-only: a save is a new row one version up,
// and a retirement is a version with Retired true. decision-instructions-are-packed-into-every-prompt
public static class InstructionTable
{
    // The Data Explorer function get_instructions, the one read of the instructions in force, by the function app and the Instructions page alike.
    public const string InForceFunction = "get_instructions";
    public static string ActiveQuery { get; } = $"{InForceFunction}()";

    // An instruction is for everyone or for one person, by the user id signed in when it was saved; one saved before For existed is everyone's.
    // decision-an-instruction-is-for-everyone-or-one-person
    public const string Everyone = "all";

    // Eve's own by role: her developers share one set and her testers another, and each of them and each manager may have some of its own, by the name its queue items carry.
    // decision-an-instruction-may-be-for-one-of-eves-own
    public static IReadOnlyList<string> Groups { get; } = [AgentNames.Developers, AgentNames.Testers];

    // Whom a name given stands for, as it is stored: Developers, Testers, one of eve's own or a person's sign-in id; null when it is none of them.
    public static string? Named(string given)
    {
        string said = string.Join(' ', given.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // As it was written first, since DevOps Manager is spelled its own way.
        foreach (string name in new[] { said, CultureInfo.InvariantCulture.TextInfo.ToTitleCase(said.ToLowerInvariant()) })
            if (AgentNames.Current(name) is var now && (Groups.Contains(now) || now != QueueTable.Eve && QueueTable.IsEves(now))) return now;
        return Guid.TryParseExact(given.Trim(), "D", out var person) ? person.ToString("D") : null;
    }

    // What one of eve's own reads when it wakes: its own instructions, and those its kind shares. Everyone's are left out, since they say how
    // an answer to a person reads.
    public static IReadOnlyList<Instruction> For(IReadOnlyList<Instruction> instructions, string name)
        => instructions.Where(instruction => string.Equals(instruction.For, name, StringComparison.OrdinalIgnoreCase) || instruction.For == AgentNames.GroupOf(name)).ToArray();

    // Every name an instruction may be for: the developers together, the testers together, then each of eve's own that has had a queue item in its name.
    public static string AgentsQuery { get; } =
        $"{EveTables.QueueItems} | where Owner matches regex {KustoText.Quote(QueueTable.AgentPattern)} | distinct Owner | order by Owner asc";

    // The instructions packed for one person: everyone's and that person's own.
    public static string ForQuery(string userId)
        => $"{ActiveQuery} | where isempty(For) or For == '{Everyone}' or For == {KustoText.Quote(userId ?? string.Empty)}";

    // get_instructions' body: the latest version of every instruction still in force, in the order they were first written, the order they are packed.
    public static string InForceBody { get; } =
        $"{EveTables.Instructions} | summarize arg_max(Version, *), CreatedAt = min(SavedAt) by Id | where Retired != true | order by CreatedAt asc, Id asc | project Id, Version, SavedAt, SavedBy, Text, Retired, CreatedAt, For";

    // Every version ever saved but the retirements, so a turn's packed instructions can be told whom each was for when it was packed.
    public static string EveryVersionQuery { get; } = $"{EveTables.Instructions} | where Retired != true | project Id, Version, SavedAt, SavedBy, Text, Retired, For";

    public const string Asker = "me";

    // Whom each packed instruction was for at that moment, by its words: all, me for the person asked, one of eve's own by name, or blank where no
    // version saved by then has those words. The one that names the assistant is nobody's to write, so it is everyone's.
    public static IReadOnlyList<string> WhoseWhenPacked(IReadOnlyList<string> packed, IReadOnlyList<Instruction> versions, string userId, DateTimeOffset packedAt)
    {
        var saved = versions.Where(version => version.SavedAt <= packedAt && (version.For == userId || !Guid.TryParse(version.For, out _)))
            .GroupBy(version => Words(version.Text), StringComparer.Ordinal)
            .ToDictionary(same => same.Key, same => same.MaxBy(version => version.SavedAt)!.For, StringComparer.Ordinal);
        return packed.Select((text, index) => saved.TryGetValue(Words(text), out string? whose) ? whose == userId ? Asker : whose
            : index == 0 && text.StartsWith(AssistantNames.InstructionStart, StringComparison.Ordinal) ? Everyone : string.Empty).ToArray();
    }

    private static string Words(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string HighestVersionQuery(string id)
        => $"{EveTables.Instructions} | where Id == {KustoText.Quote(id)} | summarize Version = max(Version)";

    public static int ReadHighestVersion(IReadOnlyList<KustoRow> rows)
        => rows.Count > 0 && int.TryParse(rows[0].Text("Version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) ? version : 0;

    // Column order is the table's, because .set-or-append matches positionally.
    public static string AppendCommand(Instruction instruction)
    {
        string savedAt = KustoText.Time(instruction.SavedAt);
        return $@".set-or-append {EveTables.Instructions} <|
datatable(Id: string, Version: int, SavedAt: datetime, SavedBy: string, Text: string, Retired: bool, For: string)
[
    {KustoText.Quote(instruction.Id)}, int({instruction.Version.ToString(CultureInfo.InvariantCulture)}), {savedAt}, {KustoText.Quote(instruction.SavedBy)}, {KustoText.Quote(instruction.Text.Trim())}, {(instruction.Retired ? "true" : "false")}, {KustoText.Quote(instruction.For.Length == 0 ? Everyone : instruction.For)}
]";
    }

    public static IReadOnlyList<Instruction> Read(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Select(row => new Instruction(
                row.Text("Id") ?? string.Empty,
                int.TryParse(row.Text("Version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) ? version : 0,
                row.Time("SavedAt") ?? default,
                row.Text("SavedBy") ?? string.Empty,
                row.Text("Text") ?? string.Empty,
                string.Equals(row.Text("Retired"), "true", StringComparison.OrdinalIgnoreCase),
                row.Text("For") is { Length: > 0 } scope ? AgentNames.Current(scope) : Everyone))
            .Where(instruction => instruction.Id.Length > 0 && !instruction.Retired && instruction.Text.Trim().Length > 0)
            .ToArray();

    // A new instruction's Id: its first words, lower-case and hyphenated, then a short stamp so two alike never collide.
    public static string NewId(string text, DateTimeOffset now)
    {
        var words = (text ?? string.Empty).ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new string(word.Where(char.IsLetterOrDigit).ToArray()))
            .Where(word => word.Length > 0)
            .Take(4);
        string stem = string.Join("-", words);
        return (stem.Length > 0 ? stem + "-" : "instruction-") + now.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
    }
}

// One version of one instruction: its words, who saved it and when, and whether it has been retired.
public sealed record Instruction(string Id, int Version, DateTimeOffset SavedAt, string SavedBy, string Text, bool Retired, string For = InstructionTable.Everyone);
