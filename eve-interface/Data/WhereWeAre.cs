using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// The note that opens a person's own Packed Prompt: the last question eve asked them and what waits on them in the queue as it stands, so "yes" or "is that
// everything" is read against what it answers. No model call. decision-the-packed-prompt-opens-with-where-we-are
public static class WhereWeAre
{
    public const string Step = "where we are";

    // Said as background, so the open list is not recited in every answer.
    public const string Opening = "Where we are, to read the prompt by and not to bring up:";
    public const string AskedLabel = "eve last asked, ";
    public const string WaitingLabel = "Waiting on them: ";

    // Past two hours or three turns a question is answered or let go, and would be read as still asked.
    public static readonly TimeSpan AskedWithin = TimeSpan.FromHours(2);
    public const int TurnsRead = 3;

    // About sixty tokens each, since every answer pays for them.
    public const int MostCharacters = 240;
    // A question to the person closes an answer; one further up is part of what was said.
    private const int ClosingCharacters = 500;
    // A dated item waits on them only once it is this near, or past; further off it is a plan.
    private const int DueWithinDays = 3;
    // More titles than the note has room for, so the rest are only counted.
    private const int TitlesRead = 30;

    // An answer closes with a question when one of its last this many chunks is one; a question further up is one it only told of.
    private const int ClosingChunks = 2;

    // The question eve's latest answers closed with, from the chunk already kept of it, so no transcript is read.
    // decision-the-packed-prompt-opens-with-where-we-are
    public static string AskedQuery(string userId, string turnId = "")
        => string.Join("\n",
            $"let Recent = materialize({EveTables.Chunks} | where Created > ago({(int)AskedWithin.TotalMinutes}m) and UserId == {KustoText.Quote(userId)} and TranscriptId != {KustoText.Quote(turnId)}",
            "| project UserId, TranscriptId, Author, Position, Chunk, Kind, Created, Write, Written = ingestion_time());",
            $"let Latest = materialize({Chunks.LatestWrite("Recent")}",
            "| summarize arg_max(Written, Chunk, Kind, Created) by TranscriptId, Author, Position);",
            $"Latest | where Author == {KustoText.Quote(TranscriptLanes.EveSummaryAuthor)}",
            $"| join kind=inner (Latest | summarize AskedAt = max(Created) by TranscriptId | top {TurnsRead} by AskedAt) on TranscriptId",
            "| order by AskedAt desc, TranscriptId asc, Position desc",
            "| extend FromTheEnd = row_number(1, TranscriptId != prev(TranscriptId))",
            $"| where FromTheEnd <= {ClosingChunks} and Kind == {KustoText.Quote(ChunkKinds.Question)}",
            "| order by AskedAt desc, FromTheEnd asc",
            "| take 1",
            "| project AskedAt, Question = Chunk");

    // The question as the note says it: the note already says who asked, so the chunk's "Eve says" is taken off.
    public static string? QuestionOf(string? chunk)
        => string.IsNullOrWhiteSpace(chunk) ? null : Shortened(Chunks.SaidByEve(chunk.Trim()).Claim);

    // What waits on the person now: their open questions, then what is due soon or overdue, read from the items alone so an answered one is never named.
    // Due is a yyyy-MM-dd day read as UTC, at most a day off the person's own; everybody else has none, since the queue is an admin's.
    public static string WaitingQuery(string userId)
        => string.Join("\n",
            $"{EveTables.QueueItems} | summarize arg_max(SavedAt, Owner, Status, Subject, Title, Priority, Due) by ItemId",
            $"| where Owner == {KustoText.Quote(userId)} and Status == 'Open' and Subject !in ('to-test', 'graph-review') and Title !startswith 'To Test'",
            $"| extend Question = Subject == {KustoText.Quote(QueueTable.ApprovalsSubject)}, DueAt = todatetime(Due)",
            $"| where Question or DueAt <= now({DueWithinDays}d)",
            "| order by Question desc, iff(Question, datetime(null), DueAt) asc, Priority asc",
            $"| summarize WaitingCount = count(), Titles = make_list(Title, {TitlesRead})",
            "| mv-expand WaitingTitle = Titles to typeof(string)",
            "| project WaitingTitle, WaitingCount");

    // The question an answer closed with, with the sentence before it when both fit, since "Can I put those live?" leans on it; null when it asked none.
    public static string? QuestionIn(string? response)
    {
        string said = MarkdownPlainText.Strip(response ?? string.Empty).Trim();
        if (said.Length > ClosingCharacters)
            said = said[^ClosingCharacters..];
        foreach (string line in said.ReplaceLineEndings("\n").Split('\n').Reverse())
        {
            var sentences = Regex.Split(line.Trim(), @"(?<=[.!?][""”’')]?)\s+").Where(sentence => sentence.Length > 0).ToArray();
            int at = Array.FindLastIndex(sentences, sentence => sentence.TrimEnd('"', '”', '’', '\'', ')').EndsWith('?'));
            if (at < 0)
                continue;
            string question = sentences[at];
            return at > 0 && sentences[at - 1].Length + 1 + question.Length <= MostCharacters ? $"{sentences[at - 1]} {question}" : Shortened(question);
        }
        return null;
    }

    // As many titles as fit, and how many more of all that wait were left out; nothing waiting is no words.
    public static string WaitingIn(IReadOnlyList<string> titles, long waiting)
    {
        var kept = new List<string>();
        foreach (string title in titles.Select(title => title.Trim()).Where(title => title.Length > 0))
        {
            if (kept.Count > 0 && kept.Sum(one => one.Length + 2) + title.Length > MostCharacters)
                break;
            kept.Add(Shortened(title));
        }
        long left = waiting - kept.Count;
        return string.Join("; ", kept) + (kept.Count > 0 && left > 0 ? $"; and {left.ToString(CultureInfo.InvariantCulture)} more" : string.Empty);
    }

    // The note, or empty when nothing was asked and nothing waits.
    public static string Text(string? question, string askedAt, string waiting)
    {
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(question))
            lines.Add($"{AskedLabel}{askedAt}: {question}");
        if (waiting.Length > 0)
            lines.Add(WaitingLabel + waiting);
        return lines.Count == 0 ? string.Empty : string.Join("\n", lines.Prepend(Opening));
    }

    private static string Shortened(string text) => text.Length <= MostCharacters ? text : text[..(MostCharacters - 1)].TrimEnd() + "…";
}
