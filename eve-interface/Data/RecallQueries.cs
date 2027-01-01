using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The small reads enrich_prompt makes for one prompt, each a query of its own so each is timed and shown as its own step; the order they run in is
// enrich_prompt's. decision-orchestration-lives-in-the-function-app
public static class RecallQueries
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static string Real(double? value) => value is double known ? $"real({known.ToString("R", Invariant)})" : "real(-1.0)";

    // The bar and the cap, whether recall goes through nodes, how close one must come and whose names the Bronze ones are.
    public static string Settings(RecallOverrides? overrides)
        => string.Join("\n",
            $"let similarity = {Real(overrides?.Similarity)};",
            $"let packedTurns = {(overrides?.PackedTurns ?? 0).ToString(Invariant)};",
            PackFunction.SettingsKql,
            $"print Bar = SimilarityBar, Cap = PackedTurnCap, ThroughNodes = {Live(RecallRankSetting.ThroughNodes)}, NodeScore = {Live(RecallRankSetting.NodeScore)}, ByPrompt = {Live(RecallRankSetting.BronzeNodesFromPrompt)}");

    private static string Live(RecallRankSetting setting) => $"coalesce({RecallSetting.LiveThresholdKql(setting.HeuristicId)}, {setting.Default.ToString("0.0###", Invariant)})";

    // The nouns and the places of a set of Texts, by the one rule Nodes is written by and a try reads its words by.
    public const string NounsAndPlacesNamed = $"let PlacesNamed = {GeoNamesLocations.ParserFunction}(Texts);\nlet NounsNamed = parse_nouns(Texts);\n";

    // parse_nouns' read, the Data Explorer function of the same name; what a word that is also a place is belongs to the step after parsing,
    // since a parse only parses. Each noun's Noun Share is the lexicons that call it a noun over those that know it, so no one lexicon decides
    // and one added or taken away only moves the share. decision-a-noun-counts-as-much-as-the-lexicons-agree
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

    // parse_locations' read, the Data Explorer function of the same name, for enrich_prompt and its Test box alike: each place the text names, as
    // said, with the place GeoNames calls it and what holds it.
    public static string ParseLocations(string text)
        => string.Join("\n",
            $"let Texts = print TranscriptId = \"\", Author = \"User\", Text = {KustoText.Quote(text)};",
            $"{GeoNamesLocations.ParserFunction}(Texts)",
            "| project Name, Location, Level, Country, Continent");

    // The asking user's turns whose very prompt was recorded more than once, the turn being asked left out, for ReplacedTurns to find an answer taken back.
    // No user is an empty list, which is nobody's turns.
    // decision-an-answer-taken-back-is-left-out-when-memory-is-read, decision-recall-goes-through-nodes-to-chunks
    public static string SaidAgain(string userId, string currentTurnId)
        => string.Join("\n",
            $"let userIds = dynamic([{(string.IsNullOrWhiteSpace(userId) ? string.Empty : KustoText.Quote(userId))}]);",
            // The UserId column is tested first, so its index skips every other user's turns rather than reading each row's Payload.
            // An empty list is nobody, never everyone: decision-the-function-app-names-whose-memory-from-the-callers-token
            $"let Said = materialize({EveTables.Transcripts} | where Role == \"{TranscriptRoles.Exchange}\"",
            "| where UserId in (userIds) or (isempty(UserId) and set_has_element(userIds, tostring(Payload.UserId)))",
            $"| where TranscriptId != {KustoText.Quote(currentTurnId)} and isnotempty(Prompt)",
            // Told apart by a hash, so each turn's words are not carried through the count.
            "| project TranscriptId, Timestamp, Prompt, Response, Asked = hash_sha256(trim(@\"\\s+\", Prompt)));",
            "let Again = Said | summarize Turns = dcount(TranscriptId) by Asked | where Turns > 1 | project Asked;",
            "Said | where Asked in (Again)",
            "| summarize arg_max(Timestamp, Prompt, Response) by TurnId = TranscriptId",
            "| project TurnId, Timestamp, Prompt, Response");

    // Each Prompt Chunk's vector is inline in ChunkRecall's read, so it is cut to five places, or the query grows long.
    public const int VectorPlaces = 5;

    // A vector as a short JSON array, each number to VectorPlaces places, close enough that a cosine moves in its fourth place at most.
    public static string Shortened(System.Text.Json.Nodes.JsonArray vector)
        => "[" + string.Join(",", vector.Select(value => value is System.Text.Json.Nodes.JsonValue number && number.TryGetValue(out double read)
            ? System.Math.Round(read, VectorPlaces).ToString("0.#####", Invariant) : "0")) + "]";
}
