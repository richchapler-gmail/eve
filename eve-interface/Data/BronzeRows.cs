using System;
using System.Linq;

namespace maas.Data;

// Where everyone who reads Bronze nodes and the lines between them reads them from: the dictionaries' rows, or, while Bronze Nodes From The Prompt is on, the prompt's for each side of a turn it
// has read and the dictionaries' for every other. Person is that person by name, since a thing nobody said in so many words is found by its own words and never by theirs.
// decision-bronze-nodes-stand-beside-the-dictionaries-rows
public sealed record BronzeRows(bool ByPrompt, string UserId = "", string Person = "")
{
    public static BronzeRows Dictionaries { get; } = new(false);

    // Whether a row is the prompt's, a column only while its rows are read.
    public const string ByPromptColumn = "ByPrompt";

    private static string Theirs => $"Theirs = isempty(Author) or Author =~ '{TranscriptLanes.UserAuthor}'";

    private static string Where(params string[] conditions) => conditions.Any(each => each.Length > 0) ? $" | where {string.Join(" and ", conditions.Where(each => each.Length > 0))}" : string.Empty;

    // Nodes as the table gives it: NodeId, TranscriptId, Created and Author. Turns narrows both by turn alone, since a side is the prompt's whatever it named there; theirs says which turns are this
    // person's to the dictionaries' rows, which hold no person; which narrows the words.
    public string Nodes(string turns = "", string which = "", string theirs = "")
        => !ByPrompt ? $"{EveTables.Nodes}{Where(which, turns, theirs)}"
            : $"(union ({Unread(EveTables.Nodes, turns, which, theirs)} | project NodeId, TranscriptId, Created, Author, {ByPromptColumn} = false),"
                + $" ({Newest(EveTables.BronzeNodes, turns)}{Where($"Position > {BronzeNodeMaking.NothingFound}", which)} | project NodeId, TranscriptId, Created, Author, {ByPromptColumn} = true))";

    // Edges the same way. What was denied is a line of its own, or a graph would say he owns what he said he doesn't.
    public string Edges(string turns = "", string which = "", string theirs = "")
        => !ByPrompt ? $"{EveTables.Edges}{Where(which, turns, theirs)}"
            : $"(union ({Unread(EveTables.Edges, turns, which, theirs)} | project SourceId, Type, TargetId, TranscriptId, Author, Created),"
                + $" ({Newest(EveTables.BronzeEdges, turns)}{Where(which)} | project SourceId, Type = iff(Denied, strcat('{BronzeNodeMaking.NotWord}', Type), Type), TargetId, TranscriptId, Author, Created))";

    // Whether the prompt has read the person's side of a turn, a side where it found nothing included.
    public static string ReadQuery(string transcriptId)
        => $"{EveTables.BronzeNodes} | where TranscriptId == {KustoText.Quote(transcriptId)} and Author == '{TranscriptLanes.UserAuthor}' | take 1 | project TranscriptId";

    private string Mine => UserId.Length == 0 ? string.Empty : $"UserId == {KustoText.Quote(UserId)}";

    private string Unread(string table, string turns, string which, string theirs)
        => $"{table}{Where(which, turns, theirs)} | extend {Theirs} | join kind=leftanti ({EveTables.BronzeNodes}{Where(Mine, turns)} | distinct TranscriptId, Theirs = Author == '{TranscriptLanes.UserAuthor}') on TranscriptId, Theirs";

    // The rows of each side's highest Write, which BronzeNodes always says, since a side named again may have no line left.
    private string Newest(string table, string turns)
        => $"{table}{Where(Mine, turns)} | join kind=inner ({EveTables.BronzeNodes}{Where(Mine, turns)} | summarize Write = max(Write) by TranscriptId, Author) on TranscriptId, Author, Write";
}
