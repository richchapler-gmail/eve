using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace maas.Data;

// One user turn and the assistant reply after it, from one session of a benchmark question's history, timed by the session's date.
public sealed record LongMemEvalExchange(
    int SessionNumber,
    string SessionId,
    string SessionKey,
    string SessionDate,
    DateTimeOffset SessionTime,
    int ExchangeNumber,
    string Prompt,
    string Response)
{
    // The benchmark dates a session, not its turns, so each exchange is a second after the one before it, keeping their order in Transcripts.
    public DateTimeOffset Time => SessionTime.AddSeconds(ExchangeNumber - 1);
}

// A LongMemEval question's history as Eve plays it: the benchmark's sessions in order, each turn as the benchmark wrote it, at the benchmark's dates.
// eve-documentation/DECISIONS.md#decision-longmemeval-is-played-as-its-studies-play-it
public static class LongMemEvalHistory
{
    // The benchmark's dates carry no zone, so a benchmark turn is read and written in UTC and its dates show as the benchmark wrote them.
    public const string TimeZone = "UTC";

    // What a loaded history turn says it is, in place of the model that wrote it.
    public const string HistoryModel = "LongMemEval history";

    public const string HistoryProvider = "longmemeval";

    // LongMemEval's own date format, such as "2023/05/20 (Sat) 02:21".
    public const string DateFormat = "yyyy/MM/dd (ddd) HH:mm";

    private static readonly Regex DatePattern = new(@"^\s*(?<date>\d{4}/\d{2}/\d{2})(?:\s*\([A-Za-z]{3}\))?(?:\s+(?<time>\d{1,2}:\d{2}))?\s*$", RegexOptions.CultureInvariant);

    // Null for a date the benchmark did not write in its own format.
    public static DateTimeOffset? ParseDate(string? text)
    {
        var match = DatePattern.Match(text ?? string.Empty);
        if (!match.Success)
            return null;

        string time = match.Groups["time"].Success ? match.Groups["time"].Value : "00:00";
        return DateTimeOffset.TryParseExact(
            $"{match.Groups["date"].Value} {time}",
            ["yyyy/MM/dd H:mm", "yyyy/MM/dd HH:mm"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    public static string FormatDate(DateTimeOffset moment)
        => moment.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture);

    // The line LongMemEval's own reader prompt puts before the question, so a temporal question is asked as of its date.
    public static string CurrentDateLine(DateTimeOffset asOf) => "Current Date: " + FormatDate(asOf);

    // The line a Threaded history puts before each session's first turn, as the benchmark's full-history prompt dates each session.
    public static string SessionDateLine(string sessionDate) => "Session Date: " + sessionDate.Trim();

    // Each question is played as its own user, so no question's history is recalled for another, as the benchmark scores them.
    public static string UserIdFor(string trialId, string questionId) => $"{trialId}-{questionId}";

    // The same parts always give the same id, so a load that is played again writes the same TurnIds rather than a second copy.
    public static string StableId(params string[] parts)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", parts)));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    // The history in the benchmark's order. A user turn opens an exchange and the assistant turn after it is its response;
    // a user turn with no reply, or a reply with no user turn before it, is an exchange with the other side empty.
    public static IReadOnlyList<LongMemEvalExchange> Exchanges(LongMemEvalQuestion question, IReadOnlyDictionary<string, IReadOnlyList<LongMemEvalTurn>> turns)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(turns);

        var exchanges = new List<LongMemEvalExchange>();

        for (int index = 0; index < question.SessionKeys.Count; index++)
        {
            string key = question.SessionKeys[index];
            string sessionId = index < question.SessionIds.Count ? question.SessionIds[index] : key;
            string date = index < question.SessionDates.Count ? question.SessionDates[index] : string.Empty;
            var time = ParseDate(date) ?? DateTimeOffset.UnixEpoch;

            if (!turns.TryGetValue(key, out var sessionTurns))
                continue;

            int number = 0;
            string? prompt = null;

            void Add(string userText, string assistantText)
            {
                number++;
                exchanges.Add(new LongMemEvalExchange(index + 1, sessionId, key, date, time, number, userText, assistantText));
            }

            foreach (var turn in sessionTurns.OrderBy(turn => turn.TurnIndex))
            {
                bool user = string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase);
                if (user)
                {
                    if (prompt is not null)
                        Add(prompt, string.Empty);
                    prompt = turn.Content;
                }
                else
                {
                    Add(prompt ?? string.Empty, turn.Content);
                    prompt = null;
                }
            }

            if (prompt is not null)
                Add(prompt, string.Empty);
        }

        return exchanges;
    }
}
