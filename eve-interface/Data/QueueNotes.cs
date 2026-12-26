using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// What an item's notes come down to: the yeses, the owner's own words and the newest note, since a model pays to read the rest at every look and the
// item's history keeps it all. decision-an-item-carries-its-newest-note-and-its-history-the-rest
public static class QueueNotes
{
    public const int MostCharacters = 2_000;
    public const int NewestCharacters = 1_000;
    // Enough that a whole list is through in an hour, and few enough for one command.
    public const int MostAtOnce = 60;
    public const string Earlier = "(Earlier notes are in this item's history.)";

    // A yes, the pieces that prove it, whose words it rests on, and what the clock counts a developer's starts by.
    private static readonly Regex Kept = new($@"^[\W_]*(?:{Regex.Escape(QueueTable.ApprovalPrefix)}|{Regex.Escape(QueueTable.PressedPrefix)}|{Regex.Escape(QueueTable.FromWordsPrefix)}|Question:|Turn:|His words:|The owner\b|Sniffed by\b|{Regex.Escape(ReadyWork.StartedByTheClock)})",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // The comment cut down, or as it was when it is short already. A paragraph is kept or left whole, but for a newest note longer than all the room there is.
    public static string Short(string comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        if (comment.Length <= MostCharacters)
            return comment;
        var parts = Regex.Split(comment, @"\r?\n[ \t]*\r?\n").Where(part => part.Trim().Length > 0 && part.Trim() != Earlier).ToList();
        int newest = parts.Count - 1;
        for (int length = parts[newest].Length; newest > 0 && length + parts[newest - 1].Length <= NewestCharacters; newest--)
            length += parts[newest - 1].Length;
        int approvedByEve = parts.FindLastIndex(part => part.TrimStart().StartsWith(QueueTable.EveApprovalPrefix, StringComparison.OrdinalIgnoreCase));
        var kept = new List<string>();
        for (int index = 0; index < newest; index++)
            if (index == approvedByEve || Kept.IsMatch(parts[index]))
                kept.Add(parts[index]);
        // An approval counts only where the comment opens with it, so what was left out is said after it.
        kept.Add(Earlier);
        kept.AddRange(parts.Skip(newest).Select(part => part.Length > MostCharacters && !Kept.IsMatch(part) ? part[..MostCharacters].TrimEnd() + "…" : part));
        string cut = string.Join("\n\n", kept);
        return cut.Length < comment.Length ? cut : comment;
    }

    // The items whose notes have outgrown that, at rest for an hour so nobody's note is lost under this one, and with no reading asked for that is unanswered.
    public static string Query(string askOpening)
        => QueueTable.LatestQuery(null, null, null) + $" | where strlen(Comment) > {MostCharacters} and SavedAt < ago(1h) and not(Comment contains {KustoText.Quote(askOpening)} and Status !in ('Done', 'Dropped'))";

    // Their next rows: only the comment changed, and saved a millisecond after the last, so nothing that reads when an item moved sees it move.
    public static IReadOnlyList<QueueItem> Shortened(IReadOnlyList<QueueItem> items)
        => items.Select(item => item with { Comment = Short(item.Comment), SavedAt = item.SavedAt.AddMilliseconds(1) }).Zip(items).Where(pair => pair.First.Comment.Length < pair.Second.Comment.Length)
            .Select(pair => pair.First).ToList();
}
