using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// PerLTQA's characters and questions rewritten as LongMemEval instances, the character as the user and their history told in date order.
// eve-documentation/DECISIONS.md#decision-perltqa-is-told-as-the-characters-own-history
public static class PerLTQAConversion
{
    public const string Benchmark = "PerLTQA";

    // The four memories a question is asked of, as the file names them, and the category each is given.
    public static IReadOnlyDictionary<string, string> Categories { get; } = new Dictionary<string, string>
    {
        ["profile"] = "profile",
        ["social_relationship"] = "social-relationship",
        ["events"] = "event",
        ["dialogues"] = "dialogue"
    };

    public const string Acknowledgement = "Noted.";

    // Undated memories are told the day before the earliest dated one; with none dated at all, from this day.
    private static readonly DateTime NoDate = new(2020, 1, 1, 9, 0, 0, DateTimeKind.Unspecified);

    public static int QuestionCount(string memoryJson, string questionsJson)
        => Questions(Parse(memoryJson), Parse(questionsJson)).Count();

    // One instance per question whose character has a memory; a character in the questions with none (one in v2) is left out.
    public static IEnumerable<JsonObject> Instances(string memoryJson, string questionsJson)
    {
        var memories = Parse(memoryJson);
        var sessionsByCharacter = new Dictionary<string, IReadOnlyList<Session>>(StringComparer.Ordinal);
        foreach (var question in Questions(memories, Parse(questionsJson)))
        {
            if (!sessionsByCharacter.TryGetValue(question.Character, out var sessions))
                sessionsByCharacter[question.Character] = sessions = SessionsOf(question.Character, memories[question.Character]!.AsObject());
            var evidence = question.References.ToHashSet(StringComparer.Ordinal);
            yield return new JsonObject
            {
                ["question_id"] = question.Id,
                ["question_type"] = question.Category,
                ["question"] = question.Text,
                ["answer"] = question.Answer,
                ["question_date"] = sessions.Count == 0 ? Date(NoDate) : Date(sessions.Max(session => session.When).AddDays(1)),
                ["haystack_session_ids"] = new JsonArray(sessions.Select(session => (JsonNode?)session.Id).ToArray()),
                ["haystack_dates"] = new JsonArray(sessions.Select(session => (JsonNode?)Date(session.When)).ToArray()),
                ["haystack_sessions"] = new JsonArray(sessions.Select(session => (JsonNode?)new JsonArray(session.Turns.Select(turn => (JsonNode?)new JsonObject
                {
                    ["role"] = turn.Role,
                    ["content"] = turn.Content,
                    ["has_answer"] = session.Keys.Overlaps(evidence)
                }).ToArray())).ToArray()),
                ["answer_session_ids"] = new JsonArray(sessions.Where(session => session.Keys.Overlaps(evidence)).Select(session => (JsonNode?)session.Id).ToArray())
            };
        }
    }

    public sealed record Question(string Character, string Id, string Category, string Text, string Answer, IReadOnlyList<string> References);

    // Characters in the file's order, numbered from one, each category's questions in turn; an id is the same on every load.
    public static IEnumerable<Question> Questions(JsonObject memories, JsonObject questions)
    {
        int characterNumber = 0;
        foreach (var (character, byCategory) in questions)
        {
            characterNumber++;
            if (!memories.ContainsKey(character) || byCategory is not JsonObject categories)
                continue;
            foreach (var (section, category) in Categories)
            {
                int number = 0;
                foreach (var item in Items(categories[section]))
                {
                    number++;
                    yield return new Question(character,
                        $"perltqa_{characterNumber.ToString("00", CultureInfo.InvariantCulture)}_{category}_{number.ToString("0000", CultureInfo.InvariantCulture)}",
                        category, Text(item, "Question"), Text(item, "Answer"),
                        section == "profile" ? ["profile"] : References(Text(item, "Reference Memory")));
                }
            }
        }
    }

    // The questions file holds each character as one object in a list; a profile's questions are a list, every other category a list of
    // objects that each name a memory and hold its questions.
    private static JsonObject Parse(string json)
    {
        var node = JsonNode.Parse(json) ?? throw new FormatException("A PerLTQA file is empty.");
        if (node is JsonObject single)
            return single;
        var merged = new JsonObject();
        foreach (var entry in node.AsArray().OfType<JsonObject>())
            foreach (var (key, value) in entry.ToArray())
            {
                entry.Remove(key);
                merged[key] = value;
            }
        return merged;
    }

    private static IEnumerable<JsonObject> Items(JsonNode? section)
        => (section as JsonArray ?? []).OfType<JsonObject>().SelectMany(item =>
            item.ContainsKey("Question") ? [item] : item.Select(pair => pair.Value).OfType<JsonArray>().SelectMany(list => list.OfType<JsonObject>()));

    // "['4_0_0']" or "['4_0_0#0']": the memory the answer is in.
    private static IReadOnlyList<string> References(string text)
        => Regex.Matches(text ?? string.Empty, @"[0-9][0-9_#]*").Select(match => match.Value).ToArray();

    private sealed record Turn(string Role, string Content);

    // Keys are the memories a session tells, as a question's reference names them: an event's, a dialogue's, every relationship's, or "profile".
    private sealed record Session(IReadOnlySet<string> Keys, string Id, DateTime When, IReadOnlyList<Turn> Turns);

    private static IReadOnlySet<string> KeysOf(params string[] keys) => keys.ToHashSet(StringComparer.Ordinal);

    private static IReadOnlyList<Session> SessionsOf(string character, JsonObject memory)
    {
        string slug = Regex.Replace(character.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        var dated = new List<Session>();
        foreach (var (key, value) in memory["events"] as JsonObject ?? new JsonObject())
            if (value is JsonObject eventMemory)
                dated.Add(new Session(KeysOf(key), $"perltqa_{slug}_event_{key}", Parsed(Text(eventMemory, "Creation Time")) ?? DateTime.MinValue,
                    [new("user", Text(eventMemory, "content")), new("assistant", Acknowledgement)]));
        foreach (var (key, value) in memory["dialogues"] as JsonObject ?? new JsonObject())
            if (value is JsonObject dialogue && dialogue["contents"] is JsonObject contents)
                foreach (var (stamp, lines) in contents)
                    dated.Add(new Session(KeysOf(key), $"perltqa_{slug}_dialogue_{key}_{stamp.Replace(' ', '_').Replace(':', '-')}",
                        Parsed(stamp) ?? DateTime.MinValue, Spoken(character, lines as JsonArray ?? [])));

        var known = dated.Where(session => session.When != DateTime.MinValue).Select(session => session.When).ToArray();
        DateTime first = known.Length == 0 ? NoDate : known.Min().Date.AddDays(-1).AddHours(9);
        var relationships = memory["social_relationship"] as JsonObject ?? new JsonObject();
        Session[] told =
        [
            new(KeysOf("profile"), $"perltqa_{slug}_profile", first, [new("user", Text(memory, "profile_description")), new("assistant", Acknowledgement)]),
            new(KeysOf(relationships.Select(pair => pair.Key).ToArray()), $"perltqa_{slug}_relationships", first.AddMinutes(1),
                [new("user", Relationships(relationships)), new("assistant", Acknowledgement)])
        ];
        // An undated memory is told just after the profile, in the file's order.
        return told.Concat(dated.Select((session, at) => session.When == DateTime.MinValue ? session with { When = first.AddMinutes(2 + at) } : session))
            .Where(session => session.Turns.Any(turn => turn.Role == "user" && turn.Content.Length > 0))
            .OrderBy(session => session.When).ThenBy(session => session.Id, StringComparer.Ordinal)
            .ToArray();
    }

    // The character's lines are the user's; anyone else's are the other side's, named, and a speaker's run of lines is one turn.
    private static IReadOnlyList<Turn> Spoken(string character, JsonArray lines)
    {
        var turns = new List<Turn>();
        foreach (string line in lines.Select(node => node?.ToString() ?? string.Empty).Where(line => line.Length > 0))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            string speaker = colon > 0 ? line[..colon].Trim() : string.Empty;
            bool isCharacter = string.Equals(speaker, character, StringComparison.OrdinalIgnoreCase);
            string role = isCharacter ? "user" : "assistant";
            string content = isCharacter && colon > 0 ? line[(colon + 1)..].Trim() : line.Trim();
            if (turns.Count > 0 && turns[^1].Role == role)
                turns[^1] = turns[^1] with { Content = turns[^1].Content + "\n" + content };
            else
                turns.Add(new Turn(role, content));
        }
        return turns;
    }

    private static string Relationships(JsonObject? relationships)
        => string.Join("\n", (relationships ?? []).Select(pair => pair.Value).OfType<JsonObject>()
            .Select(person => $"{Text(person, "Supporting Characters")}: my {Text(person, "Relationship")}. {Text(person, "Description")}".Trim()));

    // "May 12, 2022", "2022-05-12 10:00", "2018": the forms the file dates in.
    public static DateTime? Parsed(string text)
        => DateTime.TryParseExact((text ?? string.Empty).Trim(), ["yyyy-MM-dd HH:mm", "MMMM d, yyyy", "MMM d, yyyy", "MMMM yyyy", "yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var when) ? when : null;

    private static string Date(DateTime when) => when.ToString(LongMemEvalHistory.DateFormat, CultureInfo.InvariantCulture);

    private static string Text(JsonObject node, string name) => node[name]?.ToString() ?? string.Empty;
}
