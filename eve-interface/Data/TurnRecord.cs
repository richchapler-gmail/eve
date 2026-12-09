using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace maas.Data;

// One record shape for every channel, handed to the Transcribe function, which alone composes the Transcripts row.
// Every member is written on every turn, because an absent key would have to be interpreted; names match eve-functions/Functions/TranscribeTurn.cs.
public sealed record TurnRecord
{
    // When the person submitted, not when the record was sent. Round-tripped as a string so the function
    // forwards it verbatim rather than reformatting an instant it has no business reinterpreting.
    [JsonPropertyName("Timestamp")]
    public string Timestamp { get; init; } = string.Empty;

    public string ConversationId { get; init; } = string.Empty;

    public string ExchangeId { get; init; } = string.Empty;

    public string TurnId { get; init; } = string.Empty;

    // The turn before this one in its conversation, empty for the first, so recall reaches the pair before by its id.
    // eve-documentation/DECISIONS.md#decision-a-turn-records-the-turn-before-it
    public string PreviousTurnId { get; init; } = string.Empty;

    public string Channel { get; init; } = string.Empty;

    public string TranscribedBy { get; init; } = string.Empty;

    public string UserId { get; init; } = string.Empty;

    // Who a turn is recorded as when nobody is signed in, so the row still says who.
    public const string NotSignedIn = "not signed in";

    public string UserDisplayName { get; init; } = string.Empty;

    // What the turn came from, as it identifies itself: the computer's name, or the number of the phone calling Eve; empty for a test.
    public string Source { get; init; } = string.Empty;

    public string AppVersion { get; init; } = string.Empty;

    public string Prompt { get; init; } = string.Empty;

    // The prompt's vector from embed_text, as Enrich returned it; null when Enrich did not get one.
    public JsonNode? PromptEmbedding { get; init; }

    public string PackedPrompt { get; init; } = string.Empty;

    public string Response { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public string Provider { get; init; } = string.Empty;

    public string InterpretedBy { get; init; } = string.Empty;

    // Whether the answer had memory behind it, in words, on every row: EnrichClient.AnsweredWithMemory
    // or the without-memory note. Written unconditionally so the absence of the key never has to be read.
    public string Memory { get; init; } = string.Empty;

    // What Analyze made of the prompt before anything was looked up, recorded so a stored turn and a live prompt
    // come out in the same shape and can be compared.
    public string Analyze { get; init; } = string.Empty;

    public string PackerVersion { get; init; } = PromptPacker.Version;

    public JsonNode? Interpretation { get; init; }

    public JsonNode? Recall { get; init; }

    // ---- what only the desktop fills today -------------------------------------------------------

    public string FoundryHost { get; init; } = string.Empty;

    public string FoundryProject { get; init; } = string.Empty;

    // ---- what only the phone filled, kept because the record shape only appends -------------------

    public string ConnectionId { get; init; } = string.Empty;

    // ---- what the turn's one Submit reported, which both channels have ---------------------------

    public long ArmMs { get; init; }

    public string StopReason { get; init; } = string.Empty;

    // False when Eve said she could not answer, so recall leaves the turn out; eve-documentation/DECISIONS.md#decision-a-turn-eve-could-not-answer-is-not-recalled
    public bool Answered { get; init; } = true;

    public string ConfigRow { get; init; } = string.Empty;

    // HOW DELIVERY WENT. The record is written after the answer has reached the person, so whether it
    // reached them is a fact the record can carry rather than one a reader has to infer from its absence.
    public TurnDelivery Delivery { get; init; } = TurnDelivery.NotDelivered;

    // Every stage on the turn's one clock, from TurnTimings.ToJson; null only from a client that does not time its turns.
    public JsonNode? Timings { get; init; }

    // Which trial, case and step made this turn, said by the test persona; null on a turn no test made.
    // eve-documentation/DECISIONS.md#decision-memory-records-which-test-and-user-made-it
    public TrialOrigin? Test { get; init; }

    // Threaded or Unthreaded, and how many earlier turns went with the prompt; the thread itself is the rows sharing ConversationId.
    // eve-documentation/DECISIONS.md#decision-a-threads-turns-share-one-conversation-id
    public string Thread { get; init; } = string.Empty;

    public long ThreadTurns { get; init; }

    // A recorded turn sent again under its own ids and person, a millisecond after it was first recorded, so embed_turn makes the summaries and
    // vectors it never had and recall, which keeps a turn's latest row, reads the new one; delivery and timings stay with the first row.
    public static TurnRecord SentAgain(DateTimeOffset recordedAt, string conversationId, string exchangeId, string turnId, string channel, string userId,
        string userDisplayName, string prompt, string packedPrompt, string response, string model, string appVersion)
        => new()
        {
            Timestamp = recordedAt.AddMilliseconds(1).ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ConversationId = conversationId,
            ExchangeId = exchangeId,
            TurnId = turnId,
            Channel = channel,
            TranscribedBy = SentAgainBy,
            UserId = userId,
            UserDisplayName = userDisplayName,
            AppVersion = appVersion,
            Prompt = prompt,
            PackedPrompt = packedPrompt,
            Response = response,
            Model = model,
        };

    public const string SentAgainBy = "eve-interface Summarize";

    // Serialized with the property names declared, not a naming policy, because the function reads them
    // by name and a policy change would silently rename every recorded field.
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    // The turn goes as one JSON string, because the function binds its parameters by name as scalars and a
    // turn is not a scalar.
    public string ToJson() => JsonSerializer.Serialize(this, Options);
}

// One delivery, as the channel that made it reported it. Synthesis and audio are two numbers, because how long
// the voice took to make and to play are different facts and a sum answers neither.
public sealed record TurnDelivery(
    bool Delivered,
    int Characters,
    string Voice,
    long SynthesisMs,
    long AudioMs,
    string Detail)
{
    // A turn whose delivery never settled, so a reader is not left deciding whether silence meant success.
    public static readonly TurnDelivery NotDelivered = new(false, 0, string.Empty, 0, 0, string.Empty);
}
