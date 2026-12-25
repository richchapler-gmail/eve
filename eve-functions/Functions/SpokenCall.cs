using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Functions;

// A spoken call as send_event is given it: what the person said, what the voice side answered and when, one entry a saying, each recorded as a
// turn of its own, since the voice side cannot call a tool itself. decision-a-spoken-call-is-recorded-saying-by-saying
public static class SpokenCall
{
    public const string Field = "call";
    public const string SaidAtField = "saidAt";

    // Each saying costs the model calls of a turn, so a runaway list is refused rather than paid for.
    public const int MostSayings = 100;

    public sealed record Saying(string Prompt, string Response, DateTimeOffset SaidAt);

    // The sayings oldest first, empty when no call was sent; one that cannot be read refuses the send whole, so a call is never half kept.
    public static IReadOnlyList<Saying> Read(JsonObject turn, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(turn);
        if (turn[Field] is null)
            return [];
        if (Entries(turn[Field]) is not { } entries)
            throw new TranscribeRecordError($"{Field} is a list of sayings, and this was not a list");
        if (entries.Count > MostSayings)
            throw new TranscribeRecordError($"{Field} holds {entries.Count} sayings and takes {MostSayings} at most, so send it in parts");

        var sayings = new List<Saying>();
        for (int index = 0; index < entries.Count; index++)
        {
            string which = $"saying {index + 1} of {entries.Count}";
            if (entries[index] is not JsonObject entry)
                throw new TranscribeRecordError($"{which} is not a prompt, a response and a time");
            string prompt = Text(entry, "prompt"), response = Text(entry, "response"), written = Text(entry, SaidAtField);
            if (prompt.Length == 0 && response.Length == 0)
                throw new TranscribeRecordError($"{which} has neither a prompt nor a response");
            if (Time(written) is not { } saidAt)
                throw new TranscribeRecordError($"{which} has {SaidAtField} \"{written}\", which is not a time with its offset, such as 2026-12-24T09:14:05-06:00");
            if (saidAt > now)
                throw new TranscribeRecordError($"{which} has {SaidAtField} \"{written}\", which has not happened yet");
            sayings.Add(new Saying(prompt, response, saidAt));
        }

        // A chat often knows only the minute, so sayings of one minute are set a millisecond apart, in the order they were given.
        var ordered = sayings.OrderBy(saying => saying.SaidAt).ToList();
        for (int index = 1; index < ordered.Count; index++)
            if (ordered[index].SaidAt <= ordered[index - 1].SaidAt)
                ordered[index] = ordered[index] with { SaidAt = ordered[index - 1].SaidAt.AddMilliseconds(1) };
        return ordered;
    }

    // How many sayings a chat ran together as one prompt, " / " between them, and 0 for a prompt that is one thing; each but the last must end a
    // sentence, so a path or a choice typed with a slash is never taken for a talk.
    public static int RunTogether(string? prompt)
    {
        string[] parts = (prompt ?? string.Empty).Split(" / ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts.SkipLast(1).All(part => part.TrimEnd('"', '\'', '\u201D', '\u2019', ')') is { Length: > 0 } said && said[^1] is '.' or '?' or '!') ? parts.Length : 0;
    }

    // The tool takes the list as JSON text, since the gateway's tools show a chat no list of objects; a caller of the route may send the list itself.
    private static JsonArray? Entries(JsonNode? call)
    {
        if (JsonKinds.StringOrNull(call) is not { } text)
            return call as JsonArray;
        try
        {
            return text.Trim().Length == 0 ? [] : JsonNode.Parse(text) as JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // An offset is required: a bare clock time read as UTC would put a Central saying six hours early.
    private static DateTimeOffset? Time(string written)
        => DateTimeOffset.TryParseExact(written, ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            && (written.EndsWith('Z') || written.LastIndexOfAny(['+', '-']) > written.IndexOf('T', StringComparison.Ordinal)) ? at.ToUniversalTime() : null;

    // The sayings just before one, as many as Bronze Padding can ever ask for, carried with it because they may not have landed when it is chunked.
    public static JsonArray Before(IReadOnlyList<Saying> sayings, int index)
        => new(sayings.Take(index).TakeLast((int)RecallRankSetting.BronzePadding.Most).Select(saying => (JsonNode?)new JsonObject
        {
            ["prompt"] = ChunkRechunking.Cut(saying.Prompt),
            ["response"] = ChunkRechunking.Cut(saying.Response),
            [SaidAtField] = saying.SaidAt.ToString("O", CultureInfo.InvariantCulture),
        }).ToArray());

    // What Before wrote, read back as the turns the padding query adds to those already landed.
    public static IReadOnlyList<ChunkRechunking.PriorTurn> Turns(JsonArray? before)
        => (before ?? []).OfType<JsonObject>().Where(entry => Time(Text(entry, SaidAtField)) is not null)
            .Select(entry => new ChunkRechunking.PriorTurn(Text(entry, "prompt"), Text(entry, "response"), Time(Text(entry, SaidAtField))!.Value.UtcDateTime)).ToList();

    private static string Text(JsonObject entry, string name) => JsonKinds.StringOrNull(entry[name])?.Trim() ?? string.Empty;
}
