using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The small reads enrich_prompt makes for one prompt, each a query of its own so each is timed and shown as its own step; the order they run in is
// enrich_prompt's. eve-documentation/DECISIONS.md#decision-orchestration-lives-in-the-function-app
public static class RecallQueries
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static string Real(double? value) => value is double known ? $"real({known.ToString("R", Invariant)})" : "real(-1.0)";

    // No user is an empty list, which query_transcript reads as nobody's turns.
    private static string Users(string userId) => string.IsNullOrWhiteSpace(userId) ? "dynamic([])" : $"dynamic([{KustoText.Quote(userId)}])";

    // The bar, the cap, Eve's weight, the turns before, the rarity bar and the pack deviations, by the lets RankTurns ranks with.
    public static string Settings(RecallOverrides? overrides)
        => string.Join("\n",
            $"let similarity = {Real(overrides?.Similarity)};",
            $"let packedTurns = {(overrides?.PackedTurns ?? 0).ToString(Invariant)};",
            $"let eveWeight = {Real(overrides?.EveWeight)};",
            $"let turnsBefore = {(overrides?.TurnsBefore ?? (int)PackFunction.ConfigureValue).ToString(Invariant)};",
            $"let rarityBar = {Real(null)};",
            $"let packDeviations = {Real(null)};",
            PackFunction.SettingsKql,
            "print Bar = SimilarityBar, Cap = PackedTurnCap, EveWeight = EveWeighting, TurnsBefore = TurnsBefore, RarityBar = RarityBar, PackDeviations = PackDeviations");

    // parse_nouns' read, the Data Explorer function of the same name; what a word that is also a place is belongs to the step after parsing,
    // since a parse only parses. Each noun's Noun Share is the lexicons that call it a noun over those that know it, so no one lexicon decides
    // and one added or taken away only moves the share. eve-documentation/DECISIONS.md#decision-a-noun-counts-as-much-as-the-lexicons-agree
    public static string ParseNouns(string text)
        => string.Join("\n",
            $"let Texts = print TranscriptId = \"\", Author = \"User\", Text = {KustoText.Quote(text)};",
            "let Nouns = materialize(parse_nouns(Texts) | summarize First = min(Position) by Noun);",
            $"let Votes = {EveTables.Lexicon} | where Word in~ ((Nouns | project Noun))",
            "| summarize Known = dcount(Source), Called = dcountif(Source, Tag in (\"NOUN\", \"PROPN\")) by Noun = tolower(Word);",
            "Nouns",
            "| join kind=leftouter Votes on Noun",
            "| extend NounShare = iff(coalesce(Known, 0) > 0, round(todouble(Called) / Known, 4), 1.0)",
            "| order by First asc",
            "| project Noun, NounShare");

    // parse_locations' read, the Data Explorer function of the same name, for Enrich and the Test page alike: each place the text names, as
    // said, with the place GeoNames calls it and what holds it.
    public static string ParseLocations(string text)
        => string.Join("\n",
            $"let Texts = print TranscriptId = \"\", Author = \"User\", Text = {KustoText.Quote(text)};",
            $"{GeoNamesLocations.ParserFunction}(Texts)",
            "| project Name, Location, Level, Country, Continent");

    // The asking user's past turns, each once, the turn being asked left out, for ranking and for walking back.
    public static string Said(string userId, string currentTurnId)
        => string.Join("\n",
            $"let userIds = {Users(userId)};",
            $"let currentTurnId = {KustoText.Quote(currentTurnId)};",
            TranscriptQueryFunction.SaidKql("ConversationId, PreviousTurnId, Prompt, Response, Answered, PromptSummary, ResponseSummary, UserDisplayName",
                "UserDisplayName = tostring(Payload.UserDisplayName)"),
            "| project TurnId, Timestamp, ConversationId, PreviousTurnId, Prompt, Response, Answered, PromptSummary, ResponseSummary, UserDisplayName");

    // query_transcript's pile for the embedded words: every pair that can find each turn, scored. Each vector is written inline, so the words are
    // capped and each number cut to five places: 35 words at full precision made a query over 2 MB, which Data Explorer refused with a 400.
    public const int MostWordsSearched = 30;
    public const int VectorPlaces = 5;

    public static string Pile(IEnumerable<PromptWord> words, string userId, string currentTurnId, double eveWeight)
    {
        var rows = words.Where(word => word.Embedding is System.Text.Json.Nodes.JsonArray { Count: > 0 })
            .Take(MostWordsSearched)
            .Select(word => $"{KustoText.Quote(word.Noun)}, {KustoText.Quote(word.Kind)}, dynamic({Shortened((System.Text.Json.Nodes.JsonArray)word.Embedding!)})");
        return string.Join("\n",
            $"let Words = datatable(Noun:string, Kind:string, Embedding:dynamic) [{string.Join(", ", rows)}];",
            $"{TranscriptQueryFunction.Name}(Words, {Users(userId)}, {KustoText.Quote(currentTurnId)}, {Real(eveWeight)})");
    }

    // By transcript: the whole prompt against each of the user's turns, the best of its four texts, the Response's and its summary's weighed by
    // the Eve weight as the pile weighs them; the closest MostTranscriptsShown, for the recall list.
    public const int MostTranscriptsShown = 50;

    public static string PromptTurns(IReadOnlyList<double> promptVector, string userId, string currentTurnId, double eveWeight)
        => string.Join("\n",
            $"let userIds = {Users(userId)};",
            $"let currentTurnId = {KustoText.Quote(currentTurnId)};",
            $"let PromptVector = dynamic({Shortened(new System.Text.Json.Nodes.JsonArray(promptVector.Select(value => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(value)).ToArray()))});",
            TranscriptQueryFunction.SaidKql("PromptEmbedding, ResponseEmbedding, PromptSummaryEmbedding, ResponseSummaryEmbedding, Answered"),
            "| where isnull(Answered) or Answered == true",
            "| extend PromptLane = iff(array_length(PromptEmbedding) > 0, series_cosine_similarity(PromptEmbedding, PromptVector), -1.0),",
            "    PromptSummaryLane = iff(array_length(PromptSummaryEmbedding) > 0, series_cosine_similarity(PromptSummaryEmbedding, PromptVector), -1.0),",
            $"    ResponseLane = iff(array_length(ResponseEmbedding) > 0, series_cosine_similarity(ResponseEmbedding, PromptVector) * {Real(eveWeight)}, -1.0),",
            $"    ResponseSummaryLane = iff(array_length(ResponseSummaryEmbedding) > 0, series_cosine_similarity(ResponseSummaryEmbedding, PromptVector) * {Real(eveWeight)}, -1.0)",
            "| extend PromptSimilarity = max_of(PromptLane, PromptSummaryLane, ResponseLane, ResponseSummaryLane)",
            "| where PromptSimilarity > 0",
            $"| top {MostTranscriptsShown.ToString(Invariant)} by PromptSimilarity desc",
            "| project TurnId, PromptSimilarity = round(PromptSimilarity, 4)");

    // A vector as a short JSON array, each number to VectorPlaces places, close enough that a cosine moves in its fourth place at most.
    public static string Shortened(System.Text.Json.Nodes.JsonArray vector)
        => "[" + string.Join(",", vector.Select(value => value is System.Text.Json.Nodes.JsonValue number && number.TryGetValue(out double read)
            ? System.Math.Round(read, VectorPlaces).ToString("0.#####", Invariant) : "0")) + "]";

    // The user's turns that name a place inside one the prompt names, by the graph's "in" edges or their own places' nesting by get_locations (Lane
    // "within"), and the turns whose nodes or edges are one of the prompt's places (Lane "place"), each for an answered turn of this user.
    public static string Places(IEnumerable<string> promptPlaces, string userId, string currentTurnId)
        => string.Join("\n",
            $"let userIds = {Users(userId)};",
            $"let currentTurnId = {KustoText.Quote(currentTurnId)};",
            $"let PromptPlaces = dynamic([{string.Join(", ", promptPlaces.Select(KustoText.Quote))}]);",
            "let SaidIds = " + TranscriptQueryFunction.SaidKql("Answered") + " | where isnull(Answered) or Answered == true | project TurnId;",
            $"let SaidPlaces = {EveTables.TranscriptEntities} | where TranscriptId in (SaidIds) and Kind == \"{TranscriptEntities.LocationKind}\" | distinct Name = Entity;",
            $"union ({EveTables.Edges} | where TranscriptId in (SaidIds) and Type == \"in\" and TargetId in (PromptPlaces) | project Lane = \"within\", TurnId = TranscriptId, Entity = SourceId, Within = TargetId, Place = strcat(SourceId, \" in \", TargetId)),",
            $"    ({EveTables.TranscriptEntities} | where TranscriptId in (SaidIds) and Kind == \"{TranscriptEntities.LocationKind}\" | project TurnId = TranscriptId, Entity = tolower(Entity) | distinct TurnId, Entity",
            $"    | join kind=inner ({GeoNamesLocations.LookupFunction}(SaidPlaces) | project Entity = Key, Location = tolower(Location), Country = tolower(Country), Continent = tolower(Continent) | distinct Entity, Location, Country, Continent) on Entity",
            "    | mv-expand Within = pack_array(Location, Country, Continent) to typeof(string)",
            "    | where Within in (PromptPlaces) | project Lane = \"within\", TurnId, Entity, Within, Place = \"\"),",
            $"    ({EveTables.Edges} | where TranscriptId in (SaidIds) and Type == \"in\" and TargetId in (PromptPlaces) | project Lane = \"place\", TurnId = TranscriptId, Entity = \"\", Within = \"\", Place = strcat(SourceId, \" in \", TargetId)),",
            $"    ({EveTables.Nodes} | where TranscriptId in (SaidIds) and NodeId in (PromptPlaces) | project Lane = \"place\", TurnId = TranscriptId, Entity = \"\", Within = \"\", Place = NodeId)");
}
