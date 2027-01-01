using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// What was typed to find a transcript, read into the words it must hold, the day it was said and the one transcript an id names, and the query that finds it.
// Words are found in any order, words in quotation marks as they stand, and a day such as December 22 is that day where the person is.
public sealed record TranscriptSearch(IReadOnlyList<string> Words, DateOnly? Day, string TranscriptId)
{
    public const int MostWords = 20;
    public const string TooManyWords = "Search for twenty words at most, or put words in quotation marks to find them together.";

    // How much of what was pasted comes with a page's row, from a little before the first word found in it; all of it comes with one transcript read by its id.
    public const int PastedShown = 400;
    private const int PastedBefore = 100;

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static readonly Regex Id = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);
    private static readonly Regex Quoted = new("\"([^\"]*)\"", RegexOptions.CultureInvariant);
    private static readonly Regex NamedDay = new(
        @"(?<![\w/-])(?<month>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sept?(?:ember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\.?\s+(?<day>\d{1,2})(?:st|nd|rd|th)?(?:,?\s+(?<year>\d{4}))?(?![\w/-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NumberedDay = new(@"(?<![\w/-])(?:(?<year>\d{4})-(?<month>\d{1,2})-(?<day>\d{1,2})|(?<month>\d{1,2})/(?<day>\d{1,2})(?:/(?<year>\d{4}))?)(?![\w/-])", RegexOptions.CultureInvariant);

    public static TranscriptSearch Read(string? typed, DateOnly today)
    {
        string text = (typed ?? string.Empty).Replace('\u201c', '"').Replace('\u201d', '"').Trim();
        if (Id.IsMatch(text))
            return new([], null, text);
        var words = new List<string>();
        text = Quoted.Replace(text, match => { words.Add(match.Groups[1].Value.Trim()); return " "; });
        DateOnly? day = null;
        foreach (var match in NamedDay.Matches(text).Concat(NumberedDay.Matches(text)))
        {
            if (DayOf(match, today) is not { } found)
                continue;
            day = found;
            text = text.Remove(match.Index, match.Length).Insert(match.Index, " ");
            break;
        }
        words.AddRange(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.Trim(',', ';', ':', '!', '?', '(', ')', '"').TrimEnd('.')));
        return new(words.Where(word => word.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), day, string.Empty);
    }

    // A day with no year is the last one there was; one no calendar holds is no day, and stays among the words.
    private static DateOnly? DayOf(Match match, DateOnly today)
    {
        string named = match.Groups["month"].Value;
        int month = char.IsDigit(named[0]) ? int.Parse(named, CultureInfo.InvariantCulture) : Array.IndexOf(Months, named[..3].ToLowerInvariant()) + 1;
        int day = int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
        bool Is(int year) => year is >= 1 and <= 9998 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
        if (match.Groups["year"].Success)
        {
            int year = int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture);
            return Is(year) ? new DateOnly(year, month, day) : null;
        }
        // Eight years back is enough to meet a February 29.
        for (int year = today.Year; year > today.Year - 8; year--)
            if (Is(year) && new DateOnly(year, month, day) <= today)
                return new DateOnly(year, month, day);
        return null;
    }

    // A page of the person's transcripts, newest first. Place is where each stands among all of them, from 0, which is its page in get_transcript_turn, and
    // Total how many were found. Remembered is a memory made from it, given only where its own words do not hold every word looked for.
    public string Query(string userId, int page, TimeZoneInfo zone)
    {
        // Part of a word is meant, since what is looked for is half remembered.
        string Holds(string column, string word) => string.Join(" or ", Spellings(word).Select(each => $"{column} contains {KustoText.Quote(each)}"));
        string Own(string word) => string.Join(" or ", new[] { "Prompt", "Response", "Pasted" }.Select(column => Holds(column, word)));
        string day = string.Empty;
        if (Day is { } on)
            day = $"\n| where Timestamp >= {Start(on, zone)} and Timestamp < {Start(on.AddDays(1), zone)}";
        string memories = string.Empty, held = string.Empty, remembered = "''";
        if (Words.Count > 0)
        {
            string any = string.Join(" or ", Words.Select(word => Holds("Chunk", word)));
            memories = $@"let Memories = union
    ({EveTables.Chunks} | where {any} | project Chunk, TurnId = TranscriptId),
    ({EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and ({any}) | project Chunk, TranscriptIds | mv-expand TurnId = TranscriptIds to typeof(string) | project Chunk, TurnId),
    ({EveTables.GoldChunks} | where UserId == {KustoText.Quote(userId)} and ({any}) | project Chunk, TranscriptIds | mv-expand TurnId = TranscriptIds to typeof(string) | project Chunk, TurnId)
| extend Held = {string.Join(" + ", Words.Select(word => $"toint({Holds("Chunk", word)})"))}
| summarize (Held, Memory) = arg_max(Held, Chunk), {string.Join(", ", Words.Select((word, index) => $"Held{index} = countif({Holds("Chunk", word)}) > 0"))} by TurnId;
";
            held = $@"
| lookup kind=leftouter Memories on TurnId
| extend {string.Join(", ", Words.Select((word, index) => $"Own{index} = {Own(word)}"))}
| where {string.Join(" and ", Words.Select((_, index) => $"(Own{index} or coalesce(Held{index}, false))"))}";
            remembered = $"iff({string.Join(" and ", Words.Select((_, index) => $"Own{index}"))}, '', coalesce(Memory, ''))";
        }
        string one = TranscriptId.Length == 0 ? string.Empty : $"\n| where TurnId == {KustoText.Quote(TranscriptId)}";
        string from = Words.Count == 0 ? "0" : $"max_of(indexof(tolower(Pasted), {KustoText.Quote(Words[0].ToLowerInvariant())}) - {PastedBefore}, 0)";
        string pasted = TranscriptId.Length == 0 ? $"substring(Pasted, {from}, {PastedShown})" : "Pasted";
        int skip = page * Paging.RowsPerPage;
        return $@"{memories}let Found = materialize({EveTables.Transcripts}
| where Role != '{TranscriptRoles.Feedback}' and {TranscriptUser.Is(KustoText.Quote(userId))}
| extend Said = Role == '{TranscriptRoles.Exchange}'
| project Timestamp, ExchangeId, TranscriptId, Prompt = iff(Said, Prompt, ''), Response = iff(Said, Response, ''), Pasted = iff(Said, tostring(Payload.Pasted), ''),
    Channel = tostring(Payload.Channel), Model = tostring(Payload.Model), Confidence = toint(Payload.Confidence)
| summarize Timestamp = min(Timestamp), TurnId = max(TranscriptId), Prompt = max(Prompt), Response = max(Response), Pasted = max(Pasted), Channel = max(Channel), Model = max(Model), Confidence = max(Confidence) by ExchangeId
| order by Timestamp desc, ExchangeId asc
| serialize Place = row_number() - 1{day}{one}{held}
| project Timestamp, TurnId, Place, Prompt, Response, Pasted, Channel, Model, Confidence, Remembered = {remembered});
Found
| order by Place asc
| serialize Row = row_number()
| where Row > {skip.ToString(CultureInfo.InvariantCulture)}
| take {(Paging.RowsPerPage + 1).ToString(CultureInfo.InvariantCulture)}
| extend Total = toscalar(Found | count), PastedLength = strlen(Pasted), Pasted = {pasted}
| order by Row asc";
    }

    // A phone writes an apostrophe one way and a keyboard the other, so a word with one is looked for in both.
    private static IEnumerable<string> Spellings(string word) => new[] { word, word.Replace('\u2019', '\''), word.Replace('\'', '\u2019') }.Distinct(StringComparer.Ordinal);

    // A day begins at the person's midnight; where the clocks skip it, at the first moment there is.
    private static string Start(DateOnly day, TimeZoneInfo zone)
    {
        var at = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(at))
            at = at.AddMinutes(30);
        return $"datetime({TimeZoneInfo.ConvertTimeToUtc(at, zone).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)})";
    }
}
