using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// LoCoMo's file rewritten as LongMemEval instances, so it loads into Questions and Conversations by the same import and is replayed by the
// same history loader. eve-documentation/DECISIONS.md#decision-every-benchmark-shares-one-questions-table-and-one-conversations-table
public static class LoCoMoConversion
{
    public const string Benchmark = "LoCoMo";

    // LoCoMo's categories by number, as its paper names them; 5 (adversarial) carries no answer and is left out, as published evaluations leave it.
    public static IReadOnlyDictionary<int, string> Categories { get; } = new Dictionary<int, string>
    {
        [1] = "multi-hop",
        [2] = "temporal",
        [3] = "open-domain",
        [4] = "single-hop"
    };

    // Each conversation's two people, the user (speaker A) and the assistant (speaker B), as locomo10.json names them, checked 2026-11-17; the
    // rewrite keeps only the roles, so a page that names who is speaking reads them here.
    public static IReadOnlyDictionary<string, (string User, string Assistant)> Speakers { get; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["conv-26"] = ("Caroline", "Melanie"),
        ["conv-30"] = ("Jon", "Gina"),
        ["conv-41"] = ("John", "Maria"),
        ["conv-42"] = ("Joanna", "Nate"),
        ["conv-43"] = ("Tim", "John"),
        ["conv-44"] = ("Audrey", "Andrew"),
        ["conv-47"] = ("James", "John"),
        ["conv-48"] = ("Deborah", "Jolene"),
        ["conv-49"] = ("Evan", "Sam"),
        ["conv-50"] = ("Calvin", "Dave")
    };

    // The two people of the conversation a question id belongs to, such as conv-49_q043, or null for any other benchmark.
    public static (string User, string Assistant)? SpeakersOf(string? questionId)
    {
        string id = questionId ?? string.Empty;
        int at = id.IndexOf("_q", StringComparison.Ordinal);
        return at > 0 && Speakers.TryGetValue(id[..at], out var named) ? named : null;
    }

    // One question per instance, each carrying its conversation's sessions as its history: speaker A as the user, speaker B as the assistant,
    // a speaker's consecutive lines joined into one turn, a shared image's caption kept in the line, and the question dated the last session.
    public static JsonArray Convert(string locomoJson)
    {
        var samples = JsonNode.Parse(locomoJson)?.AsArray() ?? throw new FormatException("The LoCoMo file is not a JSON array.");
        var instances = new JsonArray();
        foreach (var sample in samples.OfType<JsonObject>())
        {
            string sampleId = sample["sample_id"]?.GetValue<string>() ?? $"conv-{instances.Count}";
            var conversation = sample["conversation"]?.AsObject() ?? throw new FormatException($"{sampleId} has no conversation.");
            string speakerA = conversation["speaker_a"]?.GetValue<string>() ?? string.Empty;
            var sessions = SessionsOf(sampleId, conversation, speakerA);
            if (sessions.Count == 0)
                continue;

            int number = 0;
            foreach (var qa in (sample["qa"]?.AsArray() ?? []).OfType<JsonObject>())
            {
                number++;
                int category = qa["category"]?.GetValue<int>() ?? 0;
                if (!Categories.TryGetValue(category, out string? type) || qa["answer"] is not { } answer)
                    continue;

                var evidence = Evidence(qa["evidence"]);
                instances.Add(new JsonObject
                {
                    ["question_id"] = $"{sampleId}_q{number.ToString("000", CultureInfo.InvariantCulture)}",
                    ["question_type"] = type,
                    ["question"] = qa["question"]?.GetValue<string>() ?? string.Empty,
                    ["answer"] = answer.ToString(),
                    ["question_date"] = sessions[^1].Date,
                    ["haystack_session_ids"] = new JsonArray(sessions.Select(session => (JsonNode?)session.Id).ToArray()),
                    ["haystack_dates"] = new JsonArray(sessions.Select(session => (JsonNode?)session.Date).ToArray()),
                    ["haystack_sessions"] = new JsonArray(sessions.Select(session => (JsonNode?)new JsonArray(session.Turns.Select(turn => (JsonNode?)new JsonObject
                    {
                        ["role"] = turn.Role,
                        ["content"] = turn.Content,
                        ["has_answer"] = turn.DialogueIds.Overlaps(evidence)
                    }).ToArray())).ToArray()),
                    ["answer_session_ids"] = new JsonArray(sessions.Where(session => session.Turns.Any(turn => turn.DialogueIds.Overlaps(evidence)))
                        .Select(session => (JsonNode?)session.Id).ToArray())
                });
            }
        }
        return instances;
    }

    private sealed record Turn(string Role, string Content, HashSet<string> DialogueIds);

    private sealed record Session(string Id, string Date, IReadOnlyList<Turn> Turns);

    private static List<Session> SessionsOf(string sampleId, JsonObject conversation, string speakerA)
    {
        var numbers = conversation.Select(pair => Regex.Match(pair.Key, @"^session_(\d+)$")).Where(match => match.Success)
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).Order().ToArray();
        var sessions = new List<Session>();
        foreach (int number in numbers)
        {
            var turns = new List<Turn>();
            foreach (var line in (conversation[$"session_{number}"]?.AsArray() ?? []).OfType<JsonObject>())
            {
                string role = line["speaker"]?.GetValue<string>() == speakerA ? "user" : "assistant";
                string text = line["text"]?.GetValue<string>() ?? string.Empty;
                if (line["blip_caption"]?.GetValue<string>() is { Length: > 0 } caption)
                    text = $"{text} [shares an image: {caption}]".Trim();
                string dialogueId = line["dia_id"]?.GetValue<string>() ?? string.Empty;
                if (turns.Count > 0 && turns[^1].Role == role)
                {
                    turns[^1] = turns[^1] with { Content = turns[^1].Content + "\n" + text };
                    turns[^1].DialogueIds.Add(dialogueId);
                }
                else
                {
                    turns.Add(new Turn(role, text, new HashSet<string>(StringComparer.Ordinal) { dialogueId }));
                }
            }
            if (turns.Count > 0)
                sessions.Add(new Session($"{sampleId}_session_{number.ToString(CultureInfo.InvariantCulture)}", Date(conversation[$"session_{number}_date_time"]?.GetValue<string>()), turns));
        }
        return sessions;
    }

    // "1:56 pm on 8 May, 2023" in LongMemEval's form, "2023/05/08 (Mon) 13:56"; a date that does not read is kept as written.
    public static string Date(string? locomoDate)
    {
        string text = Regex.Replace((locomoDate ?? string.Empty).Trim(), @"\b(am|pm)\b", match => match.Value.ToUpperInvariant());
        return DateTime.TryParseExact(text, ["h:mm tt 'on' d MMMM, yyyy", "h:mm tt 'on' d MMM, yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var when)
            ? when.ToString(LongMemEvalHistory.DateFormat, CultureInfo.InvariantCulture)
            : text;
    }

    // "D1:3", sometimes several in one string; each a line's dialogue id.
    private static HashSet<string> Evidence(JsonNode? evidence)
        => (evidence?.AsArray() ?? []).Select(node => node?.ToString() ?? string.Empty)
            .SelectMany(text => text.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.Ordinal);
}
