using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// The record half of Deliver: a turn in, one Transcripts row out, with the response embedded by embed_text on the way.
// The row's property names are the contract, because ingestion maps by name and KQL dynamic access is case-sensitive; RecordShape pins them.
public static class TranscribeTurn
{
    // What a record holds, written out so a change to it cannot be silent; every name is a column or a dynamic path something reads.
    public static readonly string RecordShape = string.Join("\n", new[]
    {
        "Transcripts row v13",
        "columns: TranscriptId Timestamp ConversationId ExchangeId Role Prompt PromptEmbedding PackedPrompt Response ResponseEmbedding PackerVersion Payload UserId PreviousTurnId Answered PromptSummary PromptSummaryEmbedding ResponseSummary ResponseSummaryEmbedding",
        "embedded: by embed_turn off the hub, the prompt, the response and each speaker's summary, before the row is sent",
        "payload: UserId UserDisplayName Source AppVersion TranscribedBy Channel Model Provider InterpretedBy Memory Analyze Interpretation Recall FoundryHost FoundryProject ConnectionId ArmMs StopReason ConfigRow Delivery Timings Test Thread ThreadTurns Pasted",
        "delivery: Delivered Characters Voice SynthesisMs AudioMs Detail",
        "timings: PromptToAnswerMs Spans[Stage Step StartMs Ms], with Transcribe's own embed span added here, StartMs null because it runs after the turn's clock stops",
        "test: TrialId EvaluationId EvaluationVersion StepNumber Attempt SessionId, null on a turn no test made",
        "",
    });

    // Regenerate by calling Fingerprint(), never by editing it to match, because every recorded row is read by these names.
    public const string RecordShapeSha256 = "b08ec64d2c646ea070e02f3b56cb93b0b74e629b720b77b0376a6e34b92cde18";

    // What the transport stamps on every row so Azure Data Explorer routes transcripts apart from logs.
    public const string RecordKindField = "RecordKind";
    public const string TranscriptKind = "transcript";

    public const string ExchangeRole = "Exchange";

    static TranscribeTurn()
    {
        if (GenerateModelCall.Sha256Hex(RecordShape) != RecordShapeSha256)
            throw new InvalidOperationException(
                "The record shape drifted. Run transcribe_fingerprint and update RecordShapeSha256 deliberately, because every recorded row is read by these names.");
    }

    // Who a turn is recorded as when its channel names no one: a connector with no sign-in, until it has one.
    public const string DefaultUserId = "eve";

    // The ids a gateway turn never takes from its body, so no turn can claim another's id or follow another person's turn.
    public static readonly string[] MintedForAPerson = ["TurnId", "ExchangeId", "ConversationId", "PreviousTurnId", "Timestamp"];

    // The gateway escapes the signed-in person's name so any name survives a header.
    public static string? ForwardedName(string? header)
        => string.IsNullOrWhiteSpace(header) ? null : Uri.UnescapeDataString(header).Trim() is { Length: > 0 } name ? name : null;

    public static JsonObject CompleteTurn(JsonObject turn, string? channel, DateTimeOffset now)
        => CompleteTurn(turn, channel, null, now);

    // An MCP client sends only the prompt and response and the desktop sends everything, so one function fills in what a channel leaves out.
    // When the gateway names the person, every id is minted here and the conversation is that person's, because a model wrote the body's.
    public static JsonObject CompleteTurn(JsonObject turn, string? channel, string? user, DateTimeOffset now, string? userName = null)
    {
        ArgumentNullException.ThrowIfNull(turn);
        var completed = (JsonObject)turn.DeepClone();

        void Fill(string name, string value)
        {
            if (Text(completed, name).Length == 0)
                completed[name] = value;
        }

        // The MCP way names its parameters in lowercase; the desktop's record names them as Transcripts does.
        foreach (var (lower, proper) in new[] { ("prompt", "Prompt"), ("response", "Response"), ("pasted", "Pasted") })
            if (Text(completed, proper).Length == 0 && Text(completed, lower).Length > 0)
                completed[proper] = Text(completed, lower);

        // How sure the answer was, 0 to 100, as the chat said it; 0 is "I don't know", so the turn is not recalled as an answer.
        // eve-documentation/DECISIONS.md#decision-every-answer-carries-its-confidence
        if (completed["Confidence"] is null && completed["confidence"] is { } said)
            completed["Confidence"] = said.DeepClone();
        if (Confidence(completed) is 0 && completed["Answered"] is null)
            completed["Answered"] = false;

        if (!string.IsNullOrWhiteSpace(channel))
            completed["Channel"] = channel.Trim();

        if (!string.IsNullOrWhiteSpace(user))
        {
            completed["UserId"] = user.Trim();
            if (!string.IsNullOrWhiteSpace(userName))
                completed["UserDisplayName"] = userName.Trim();
            foreach (string minted in MintedForAPerson)
                completed.Remove(minted);
        }

        string turnId = Text(completed, "TurnId");
        if (turnId.Length == 0)
        {
            turnId = Guid.NewGuid().ToString("N");
            completed["TurnId"] = turnId;
        }

        Fill("ExchangeId", turnId);
        string conversationChannel = Text(completed, "Channel").Length == 0 ? "unnamed" : Text(completed, "Channel");
        Fill("ConversationId", string.IsNullOrWhiteSpace(user)
            ? $"{conversationChannel}-{now.UtcDateTime:yyyyMMdd}"
            : $"{conversationChannel}-{user.Trim()}-{now.UtcDateTime:yyyyMMdd}");
        Fill("Timestamp", now.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
        Fill("UserId", DefaultUserId);
        return completed;
    }

    // The turn arrives as one JSON string, because the clients send parameters by name and as scalars.
    public static JsonObject ReadTurn(JsonNode? turn)
    {
        if (turn is JsonObject already)
            return already;

        string? text = JsonKinds.StringOrNull(turn);
        if (string.IsNullOrWhiteSpace(text))
            throw new TranscribeRecordError("no turn was sent");

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(text);
        }
        catch (JsonException error)
        {
            throw new TranscribeRecordError("the turn was not JSON: " + error.Message);
        }

        return parsed as JsonObject ?? throw new TranscribeRecordError("the turn was JSON but not an object");
    }

    // Every key is written on every row, because "this channel does not have this" and "this turn had none of it" are different facts.
    public static JsonObject BuildRow(JsonObject turn)
    {
        ArgumentNullException.ThrowIfNull(turn);

        string turnId = Text(turn, "TurnId");
        string conversationId = Text(turn, "ConversationId");
        string exchangeId = Text(turn, "ExchangeId");

        var missing = new[] { (Name: "TurnId", Value: turnId), (Name: "ConversationId", Value: conversationId), (Name: "ExchangeId", Value: exchangeId) }
            .Where(field => field.Value.Length == 0)
            .Select(field => field.Name)
            .ToArray();

        if (missing.Length > 0)
            throw new TranscribeRecordError("the turn carries no " + string.Join(", ", missing) + ", so nothing could cite it");

        string timestamp = Text(turn, "Timestamp");
        if (timestamp.Length == 0)
            throw new TranscribeRecordError("the turn carries no Timestamp, so it cannot be placed in the conversation");

        var payload = new JsonObject
        {
            ["UserId"] = Text(turn, "UserId"),
            ["UserDisplayName"] = Text(turn, "UserDisplayName"),
            ["Source"] = Text(turn, "Source"),
            ["AppVersion"] = Text(turn, "AppVersion"),
            ["TranscribedBy"] = Text(turn, "TranscribedBy"),
            ["Channel"] = Text(turn, "Channel"),
            ["Model"] = Text(turn, "Model"),
            ["Provider"] = Text(turn, "Provider"),
            ["InterpretedBy"] = Text(turn, "InterpretedBy"),
            ["Memory"] = Text(turn, "Memory"),
            ["Analyze"] = Text(turn, "Analyze"),
            ["Interpretation"] = Node(turn, "Interpretation"),
            ["Recall"] = Node(turn, "Recall"),
            ["FoundryHost"] = Text(turn, "FoundryHost"),
            ["FoundryProject"] = Text(turn, "FoundryProject"),
            ["ConnectionId"] = Text(turn, "ConnectionId"),
            ["ArmMs"] = Number(turn, "ArmMs"),
            ["StopReason"] = Text(turn, "StopReason"),
            ["ConfigRow"] = Text(turn, "ConfigRow"),
            ["Delivery"] = Delivery(turn),
            ["Timings"] = Node(turn, "Timings"),
            ["Test"] = Node(turn, "Test"),
            ["Thread"] = Text(turn, "Thread"),
            ["ThreadTurns"] = Number(turn, "ThreadTurns"),
            // What the person pasted or attached, kept apart from what they typed so it never reads as theirs; Nodes and Edges read Prompt and
            // Response only, so it stays out of the graph.
            ["Pasted"] = Text(turn, "Pasted"),
            ["Confidence"] = Confidence(turn),
        };

        return new JsonObject
        {
            ["TranscriptId"] = turnId,
            ["Timestamp"] = timestamp,
            ["ConversationId"] = conversationId,
            ["ExchangeId"] = exchangeId,
            ["Role"] = ExchangeRole,
            ["Prompt"] = Text(turn, "Prompt"),
            ["PromptEmbedding"] = Node(turn, "PromptEmbedding"),
            ["PackedPrompt"] = Text(turn, "PackedPrompt"),
            ["Response"] = Text(turn, "Response"),
            ["ResponseEmbedding"] = Node(turn, "ResponseEmbedding"),
            ["PackerVersion"] = Text(turn, "PackerVersion"),
            ["Payload"] = payload,
            // Columns of their own, captured once as the row is written, so recall filters and follows them without parsing Payload.
            // eve-documentation/DECISIONS.md#decision-a-turn-records-the-turn-before-it
            ["UserId"] = Text(turn, "UserId"),
            ["PreviousTurnId"] = Text(turn, "PreviousTurnId"),
            // eve-documentation/DECISIONS.md#decision-a-turn-eve-could-not-answer-is-not-recalled
            ["Answered"] = turn["Answered"] is null || Flag(turn, "Answered"),
            // Each speaker's facts and their vectors, filled by embed_turn as it embeds the words; empty until then.
            ["PromptSummary"] = string.Empty,
            ["PromptSummaryEmbedding"] = null,
            ["ResponseSummary"] = string.Empty,
            ["ResponseSummaryEmbedding"] = null,
            [RecordKindField] = TranscriptKind,
        };
    }

    // A turn whose client sent no delivery block reads as not delivered, with every number zero.
    // Synthesis and audio stay two numbers: making the voice and playing it are different facts about a spoken turn.
    private static JsonObject Delivery(JsonObject turn)
    {
        var block = turn["Delivery"] as JsonObject ?? new JsonObject();

        return new JsonObject
        {
            ["Delivered"] = Flag(block, "Delivered"),
            ["Characters"] = Number(block, "Characters"),
            ["Voice"] = Text(block, "Voice"),
            ["SynthesisMs"] = Number(block, "SynthesisMs"),
            ["AudioMs"] = Number(block, "AudioMs"),
            ["Detail"] = Text(block, "Detail"),
        };
    }

    private static string Text(JsonObject turn, string name)
        => JsonKinds.StringOrNull(turn[name])?.Trim() ?? string.Empty;

    // int(value) for an int or a float, and 0 for anything else, bool included.
    private static long Number(JsonObject turn, string name)
    {
        var value = turn[name];

        if (JsonKinds.TryReadInteger(value, out long whole))
            return whole;

        return JsonKinds.TryReadDouble(value, out double number) ? (long)Math.Truncate(number) : 0;
    }

    private static bool Flag(JsonObject turn, string name) => JsonKinds.IsTruthy(turn[name]);

    // The answer's confidence held to 0 to 100, or null when the caller gave none, which is unknown and not zero.
    public static int? Confidence(JsonObject turn)
        => JsonKinds.TryReadInteger(turn["Confidence"], out long sure) ? (int)Math.Clamp(sure, 0, 100) : null;

    // Structured values pass through as they arrived; null and absent are the same fact here.
    private static JsonNode? Node(JsonObject turn, string name)
        => turn[name] is JsonObject or JsonArray ? turn[name]!.DeepClone() : null;

    // What embed_turn reports for the Response, which it no longer embeds, so the desktop's Deliver line says why rather than nothing.
    public const string ResponseNotEmbeddedReason = "the response is read through its summary and chunks, so it is not embedded";

    public static JsonObject ResponseNotEmbedded() => new() { ["embedded"] = false, ["reason"] = ResponseNotEmbeddedReason };

    // A channel that ran no Enrich sends no prompt vector, and recall searches prompts by vector, so the prompt is embedded here as the response is.
    public static Task<JsonObject> EmbedPromptAsync(JsonObject row, EmbedTexts embed, CancellationToken cancellationToken)
        => EmbedAsync(row, "Prompt", "PromptEmbedding", "prompt", embed, cancellationToken);

    // A speaker's summary embedded as its words are, so recall matches the summary as it matches the raw words.
    public static Task<JsonObject> EmbedSummaryAsync(JsonObject row, string summaryColumn, EmbedTexts embed, CancellationToken cancellationToken)
        => EmbedAsync(row, summaryColumn, summaryColumn + "Embedding", summaryColumn, embed, cancellationToken);

    private static async Task<JsonObject> EmbedAsync(
        JsonObject row,
        string textColumn,
        string vectorColumn,
        string what,
        EmbedTexts embed,
        CancellationToken cancellationToken)
    {
        if (row[vectorColumn] is JsonArray { Count: > 0 })
            return new JsonObject { ["embedded"] = false, ["reason"] = "the caller sent a vector" };

        string text = JsonKinds.StringOrNull(row[textColumn]) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject { ["embedded"] = false, ["reason"] = $"the turn has no {what} to embed" };

        List<double>? vector;
        string refusal;
        try
        {
            var embedded = (await embed([text], cancellationToken).ConfigureAwait(false))[0];
            (vector, refusal) = (embedded.Vector is { Count: > 0 } ? embedded.Vector : null, embedded.Refusal);
            if (vector is null && refusal.Length == 0)
                refusal = $"embed_text returned no vector for the {what}";
        }
        catch (Exception error)
        {
            return new JsonObject { ["embedded"] = false, ["error"] = ExceptionText.Of(error) };
        }

        if (vector is null)
            return new JsonObject { ["embedded"] = false, ["error"] = refusal };

        row[vectorColumn] = new JsonArray(vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        return new JsonObject { ["embedded"] = true, ["dimensions"] = vector.Count };
    }

    // Each step's own milliseconds from the clock's marks, in the order the turn runs them, so the slow one is named rather than guessed.
    public static JsonObject StepTimings(long built, long responseEmbedded, long promptEmbedded, long done) => new()
    {
        ["buildMs"] = built,
        ["embedResponseMs"] = responseEmbedded - built,
        ["embedPromptMs"] = promptEmbedded - responseEmbedded,
        ["sendMs"] = done - promptEmbedded,
        ["totalMs"] = done,
    };

    static long Ms(JsonNode? node) => JsonKinds.TryReadInteger(node, out long value) ? value : 0;

    // The transcribe row's message: every step's time and the row's size, on one line.
    public static string TimingsLine(JsonObject steps, int bytes)
        => $"Transcribed a turn in {Ms(steps["totalMs"])} ms: build {Ms(steps["buildMs"])} ms, "
            + (Ms(steps["embedResponseMs"]) > 0 ? $"embed response {Ms(steps["embedResponseMs"])} ms, " : string.Empty)
            + $"embed prompt {Ms(steps["embedPromptMs"])} ms, "
            + (steps["summarizeMs"] is not null ? $"summarize and embed summaries {Ms(steps["summarizeMs"])} ms alongside, " : string.Empty)
            + $"send {Ms(steps["sendMs"])} ms ({bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes)";

    // A transcribe row in Logs for the turn the row records, as the Event Hub carries it to fnLogsFromEventHub.
    public static byte[] TimingsRecord(JsonObject row, string? channel, string message, long durationMs, string level = maas.Data.LogLevels.Info)
        => maas.Data.SendEvent.Encode(new maas.Data.LogCapture(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, maas.Data.LogTypes.Transcribe,
            string.Empty, string.Empty, level, JsonKinds.StringOrNull(row["ConversationId"]) ?? string.Empty, string.Empty, message, string.Empty,
            durationMs, channel ?? string.Empty, JsonKinds.StringOrNull(row["TranscriptId"]) ?? string.Empty, maas.Diagnostics.AppLog.CurrentSource),
            maas.Data.SendEvent.LogKind);

    // The exact bytes sent, so what the result reports and what the Event Hub receives cannot differ.
    public static byte[] RowBytes(JsonObject row) => Encoding.UTF8.GetBytes(row.ToJsonString());

    // Proves the running record shape is this repository's shape, with no send.
    public static JsonObject Fingerprint()
    {
        string digest = GenerateModelCall.Sha256Hex(RecordShape);
        return new JsonObject
        {
            ["sha256"] = digest,
            ["bytes"] = Encoding.UTF8.GetByteCount(RecordShape),
            ["matchesSource"] = digest == RecordShapeSha256,
            ["declared"] = RecordShapeSha256,
        };
    }
}

// A turn that cannot be written down: no id to cite it by, or nothing where the turn should be.
public sealed class TranscribeRecordError : Exception
{
    public TranscribeRecordError(string message) : base(message)
    {
    }
}
