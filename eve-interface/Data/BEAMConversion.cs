using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// BEAM's conversations, gathered by Download from one scale's chat.json and probing_questions.json, rewritten as LongMemEval instances.
// eve-documentation/DECISIONS.md#decision-beam-is-read-from-its-repository-at-a-fixed-commit
public static class BEAMConversion
{
    public const string Benchmark = "BEAM";

    // The repository's commit the files are read at, so a scale's questions cannot move under a frozen question set.
    public const string Commit = "b2da22eac88bb0874c64665f13457eb99835774a";

    // Each scale's conversations by number; 10M is left out, since one of its conversations alone runs past what one instance can carry.
    public static IReadOnlyDictionary<string, int> Conversations { get; } = new Dictionary<string, int>
    {
        ["100K"] = 20,
        ["500K"] = 35,
        ["1M"] = 35
    };

    // Each scale a set, by its id.
    public static IReadOnlyDictionary<string, string> Scales { get; } = new Dictionary<string, string>
    {
        ["beam-100k"] = "100K",
        ["beam-500k"] = "500K",
        ["beam-1m"] = "1M"
    };

    public static string FileUrl(string scale, int conversation, string file)
        => $"https://raw.githubusercontent.com/mohammadtavakoli78/BEAM/{Commit}/chats/{scale}/{conversation.ToString(CultureInfo.InvariantCulture)}/{file}";

    public const string ChatFile = "chat.json";

    public const string QuestionsFile = "probing_questions/probing_questions.json";

    // Undated sessions before the first dated one take this day.
    private static readonly DateTime NoDate = new(2024, 1, 1, 9, 0, 0, DateTimeKind.Unspecified);

    // ".. ->-> 1,1": the generator's mark of a turn's batch and place, not part of what was said.
    private static readonly Regex TurnMark = new(@"\s*->->\s*\d+\s*,\s*\d+\s*$", RegexOptions.Compiled);

    // One conversation of the file Download writes, an array of { conversation, chat, probing_questions }, the last two as the repository
    // serves them; the desktop and the function app gather through it alike.
    public static void WriteConversation(Utf8JsonWriter writer, int conversation, string chat, string questions)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteNumber("conversation", conversation);
        writer.WritePropertyName("chat");
        writer.WriteRawValue(chat);
        writer.WritePropertyName("probing_questions");
        writer.WriteRawValue(questions);
        writer.WriteEndObject();
    }

    public static int QuestionCount(string gathered)
    {
        using var document = JsonDocument.Parse(gathered);
        return document.RootElement.EnumerateArray().Sum(entry => Questions(JsonNode.Parse(entry.GetProperty("probing_questions").GetRawText())!.AsObject()).Count());
    }

    public static IEnumerable<JsonObject> Instances(string gathered, string scale)
    {
        using var document = JsonDocument.Parse(gathered);
        foreach (var entry in document.RootElement.EnumerateArray())
            foreach (var instance in Instances(entry.GetProperty("conversation").GetInt32(), entry.GetProperty("chat").GetRawText(),
                entry.GetProperty("probing_questions").GetRawText(), scale))
                yield return instance;
    }

    // One conversation's questions from its two files as the repository serves them, so a scale is rewritten a conversation at a time and
    // its million-token conversations are never all held at once.
    public static IEnumerable<JsonObject> Instances(int conversation, string chat, string probingQuestions, string scale)
    {
        var sessions = Sessions(scale, conversation, JsonNode.Parse(chat)!.AsArray());
        var questions = JsonNode.Parse(probingQuestions)!.AsObject();
        DateTime asked = sessions.Count == 0 ? NoDate : sessions.Max(session => session.When).Date.AddDays(1).AddHours(9);
        foreach (var question in Questions(questions))
        {
            var evidence = question.Evidence.ToHashSet();
            yield return new JsonObject
            {
                ["question_id"] = $"beam_{scale.ToLowerInvariant()}_{conversation.ToString("000", CultureInfo.InvariantCulture)}_{question.Category}_{question.Number.ToString("00", CultureInfo.InvariantCulture)}"
                    + (question.Category == "abstention" ? LongMemEvalPublication.AbstentionSuffix : string.Empty),
                ["question_type"] = question.Category.Replace('_', '-'),
                ["question"] = question.Text,
                ["answer"] = question.Answer,
                ["question_date"] = Date(asked),
                ["haystack_session_ids"] = new JsonArray(sessions.Select(session => (JsonNode?)session.Id).ToArray()),
                ["haystack_dates"] = new JsonArray(sessions.Select(session => (JsonNode?)Date(session.When)).ToArray()),
                ["haystack_sessions"] = new JsonArray(sessions.Select(session => (JsonNode?)new JsonArray(session.Turns.Select(turn => (JsonNode?)new JsonObject
                {
                    ["role"] = turn.Role,
                    ["content"] = turn.Content,
                    ["has_answer"] = evidence.Contains(turn.Id)
                }).ToArray())).ToArray()),
                ["answer_session_ids"] = new JsonArray(sessions.Where(session => session.Turns.Any(turn => evidence.Contains(turn.Id))).Select(session => (JsonNode?)session.Id).ToArray())
            };
        }
    }

    public sealed record Question(string Category, int Number, string Text, string Answer, IReadOnlyList<int> Evidence);

    // Ten abilities, two questions each, in the file's order. An answer is whichever field the ability keeps it in; instruction and preference
    // questions have no answer, only what a compliant one does, which is what the judge is given.
    public static IEnumerable<Question> Questions(JsonObject byCategory)
    {
        foreach (var (category, list) in byCategory)
        {
            int number = 0;
            foreach (var item in (list as JsonArray ?? []).OfType<JsonObject>())
            {
                number++;
                string answer = new[] { "answer", "ideal_answer", "ideal_response", "ideal_summary", "expected_compliance" }
                    .Select(name => item[name]?.ToString() ?? string.Empty).FirstOrDefault(text => text.Length > 0) ?? string.Empty;
                yield return new Question(category, number, item["question"]?.ToString() ?? string.Empty, answer, Ids(item["source_chat_ids"]));
            }
        }
    }

    // A list of message ids, or an object of such lists (a contradiction's first and second statements), or nothing.
    private static IReadOnlyList<int> Ids(JsonNode? node) => node switch
    {
        JsonArray list => list.Select(value => value is JsonValue number && number.TryGetValue<int>(out int id) ? id : -1).Where(id => id >= 0).ToArray(),
        JsonObject named => named.SelectMany(pair => Ids(pair.Value)).ToArray(),
        _ => []
    };

    private sealed record Turn(int Id, string Role, string Content);

    private sealed record Session(string Id, DateTime When, IReadOnlyList<Turn> Turns);

    // Batches of sessions in order; a session takes the date its user names, else the last one named, a minute after the session before it.
    private static IReadOnlyList<Session> Sessions(string scale, int conversation, JsonArray batches)
    {
        var sessions = new List<Session>();
        DateTime day = NoDate.Date;
        int ordinal = 0;
        foreach (var batch in batches.OfType<JsonObject>())
        {
            int batchNumber = batch["batch_number"]?.GetValue<int>() ?? sessions.Count + 1;
            int sessionNumber = 0;
            foreach (var turns in (batch["turns"] as JsonArray ?? []).OfType<JsonArray>())
            {
                sessionNumber++;
                var messages = turns.OfType<JsonObject>().ToArray();
                string? anchor = messages.Select(message => message["time_anchor"]?.ToString()).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
                if (Parsed(anchor) is { } named && named.Date != day)
                {
                    day = named.Date;
                    ordinal = 0;
                }
                var read = messages.Select(message => new Turn(message["id"]?.GetValue<int>() ?? -1, message["role"]?.ToString() ?? "user",
                    TurnMark.Replace(message["content"]?.ToString() ?? string.Empty, string.Empty))).Where(turn => turn.Content.Length > 0).ToArray();
                if (read.Length == 0)
                    continue;
                sessions.Add(new Session($"beam_{scale.ToLowerInvariant()}_{conversation.ToString("000", CultureInfo.InvariantCulture)}_b{batchNumber.ToString("00", CultureInfo.InvariantCulture)}_s{sessionNumber.ToString("000", CultureInfo.InvariantCulture)}",
                    day.AddHours(9).AddMinutes(ordinal++), read));
            }
        }
        return sessions;
    }

    // "March-15-2024", the form its users date in.
    public static DateTime? Parsed(string? text)
        => DateTime.TryParseExact((text ?? string.Empty).Trim(), ["MMMM-d-yyyy", "MMMM-dd-yyyy", "MMM-d-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : null;

    private static string Date(DateTime when) => when.ToString(LongMemEvalHistory.DateFormat, CultureInfo.InvariantCulture);
}
