using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using maas.Data;

namespace maas.Functions;

// One manager whose job runs on the factory's clock, as a row: its name, its own queue item, where its words are kept, when it is due and what it
// may read. A manager is added here and nowhere else. decision-a-manager-is-a-row-and-one-loop-runs-them-all
public sealed record ManagerJob(string Name, string ItemId, string Subject, ModelJob Model, IReadOnlyList<string> Tools)
{
    // Names it in storage and on its Costs rows.
    public string Caller { get; } = Name.ToLowerInvariant().Replace(' ', '-').Replace("'", "", StringComparison.Ordinal);
    // Its folder there, for one whose folder is not its name.
    public string? Folder { get; init; }
    public string GroundingPath => $".claude/skills/{Folder ?? Caller}/SKILL.md";
    // The scheduled task's own words, whole, beside the grounding; a manager that only answers asks has none.
    public string InstructionsPath => $".claude/skills/{Folder ?? Caller}/INSTRUCTIONS.md";

    // The Central times of day it looks by itself; none for one that is only asked.
    public IReadOnlyList<TimeOnly> DueAt { get; init; } = [];
    // How many items one look may add, and the place one gets when it says the matter is pressing.
    public int MostItems { get; init; } = 3;
    public double PressingPriority { get; init; } = 1000;

    // The latest time it was due, by which one look is known from the next.
    public DateTime? LastDue(DateTimeOffset now)
    {
        var local = ManagerJobs.Local(now);
        return DueAt.Count == 0 ? null : DueAt.SelectMany(time => new[] { local.Date + time.ToTimeSpan(), local.Date.AddDays(-1) + time.ToTimeSpan() }).Where(due => due <= local).Max();
    }

    public string LookId(DateTime due) => $"{Caller}-{due.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}";
}

public static class ManagerJobs
{
    public const string ReadChanges = "read_changes", ReadFile = "read_file", ListFiles = "list_files", ReadItem = "read_item";
    public const string ListItems = "list_items", ListCommits = "list_commits", ReadLogs = "read_logs", ReadPull = "read_pull", FindCode = "find_code";

    // How a model asks for each, and the whole of what a manager here can do: every one reads.
    public static IReadOnlyDictionary<string, string> HowToAsk { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ReadChanges] = """{"tool": "read_changes", "path": "a changed file"}""",
        [FindCode] = """{"tool": "find_code", "words": "what the code does, or its name"}, the functions that match best, each with its file and lines, what it says it does, what it calls and who calls it; ask this before read_file, then read only those lines""",
        [ReadFile] = """{"tool": "read_file", "path": "a file", "from": 1, "to": 200, "at": "pull" or "main"}, "pull" being the change as it stands and "main" what is live; lines come back numbered; in a long file add "find": "words standing on a line" and leave out from and to, for each place they stand with the lines around it""",
        [ListFiles] = """{"tool": "list_files", "words": "part of a path", "at": "pull" or "main"}""",
        [ReadItem] = """{"tool": "read_item", "itemId": "q-..."}""",
        [ListItems] = """{"tool": "list_items", "words": "words a title or description holds", "status": "Open"}, a line for each queue item, the first 60; leave status out for every status, closed ones too""",
        [ListCommits] = """{"tool": "list_commits", "count": 30}, what went live last, newest first; the number after # is its pull request""",
        [ReadPull] = """{"tool": "read_pull", "pull": 796}, what one pull request changed, the files too long to show named""",
        [ReadLogs] = """{"tool": "read_logs", "type": "deploy", "level": "ERROR", "search": "words", "minutes": 1440, "limit": 50}, leaving out what you do not need""",
    };

    public static ManagerJob Security { get; } = new(ManagerAsks.SecurityManager, "q-a3ff699d40", "security", JobModels.SecurityManager, [ReadChanges, FindCode, ReadFile, ListFiles, ReadItem]);

    // The category a manager's items stand under: its name without the word Manager, which SubjectIcons lists for each.
    public static string Category(ManagerJob job) => job.Name.Replace(" Manager", string.Empty, StringComparison.Ordinal);

    // The day's own look over everything that went live, beside the readings asked of it, on the same item and with more to read.
    public static ManagerJob SecurityDaily { get; } = Security with
    {
        Tools = [ListCommits, ReadPull, FindCode, ReadFile, ListFiles, ReadLogs, ListItems, ReadItem], DueAt = [new TimeOnly(5, 0)], PressingPriority = -2,
    };

    public static IReadOnlyList<ManagerJob> All { get; } = [SecurityDaily];

    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById(DisplayTimeZoneSettings.DefaultZone);

    public static DateTime Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Central).DateTime;
}
