using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// The note every Packed Prompt opens with: the last question eve asked the person, and what waits on them now, so a prompt that names nothing, "yes" or
// "is that everything", is read against what it answers. No model call. decision-the-packed-prompt-opens-with-where-we-are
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

    public static string AskedQuery(string userId, string turnId = "")
        => string.Join("\n",
            $"{EveTables.Transcripts} | where Timestamp > ago({(int)AskedWithin.TotalMinutes}m) and Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))}",
            $"| where isnotempty(Response) and TranscriptId != {KustoText.Quote(turnId)}",
            "| summarize arg_min(Timestamp, Response) by ExchangeId",
            $"| top {TurnsRead} by Timestamp desc",
            "| project AskedAt = Timestamp, Response");

    // The person's first open items; everybody else has none, since the queue is an admin's.
    public static string WaitingQuery(string userId)
        => string.Join("\n",
            $"{EveTables.QueueItems} | summarize arg_max(SavedAt, Owner, Status, Title, Description, Priority) by ItemId",
            $"| where Owner == {KustoText.Quote(userId)} and Status == 'Open'",
            "| top 3 by Priority asc",
            "| project WaitingTitle = Title, Description");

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

    // What waits, from the person's first item: the first sentence of each numbered line, which is how the one list is written, or else the items' titles.
    public static string WaitingIn(IReadOnlyList<(string Title, string Description)> items)
    {
        if (items.Count == 0)
            return string.Empty;
        string forThem = items[0].Description.Split("For the workers:", 2)[0];
        var asks = Regex.Matches(forThem, @"^\s*\d+[.)]\s+(.+)$", RegexOptions.Multiline)
            .Select(line => Regex.Split(line.Groups[1].Value.Trim(), @"(?<=[.!?])\s+")[0].TrimEnd('.')).ToList();
        if (asks.Count == 0)
            asks = items.Select(item => item.Title.Trim()).Where(title => title.Length > 0).ToList();
        var kept = new List<string>();
        foreach (string ask in asks)
        {
            if (kept.Count > 0 && kept.Sum(one => one.Length + 2) + ask.Length > MostCharacters)
                break;
            kept.Add(Shortened(ask));
        }
        int left = asks.Count - kept.Count;
        return string.Join("; ", kept) + (left > 0 ? $"; and {left.ToString(CultureInfo.InvariantCulture)} more" : string.Empty);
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
