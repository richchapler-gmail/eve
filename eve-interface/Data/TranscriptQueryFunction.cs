using System.Linq;

namespace maas.Data;

// query_transcript: the pile, a row per past turn, pair and prompt word that found it, so RankTurns counts a turn's hits and names its pair.
// eve-documentation/DECISIONS.md#decision-recall-scores-a-pile-of-pairs
public static class TranscriptQueryFunction
{
    public const string Name = "query_transcript";

    public const string SentenceMatch = "Sentence";

    public static string Command
        => ".create-or-alter function with (folder = \"graph\", docstring = \"The pile: the past turns of the users named, nobody when none is, the turn being asked left out and a turn Eve could not answer left out, a row per turn, pair and prompt word, each the best of that pair for that word: the prompt's nouns and places against each of the turn's four texts, the Prompt's and the Response's words and their summaries, the Response's weighed by the Eve weight (Noun>Sentence, Location>Sentence), and against the nouns and places in each of the four in TranscriptEntities, each text's vector from EntityVectors (Noun>Noun, Location>Location); each row names the Lane that scored it; closest first.\", skipvalidation = true) " +
           $"{Name}(nouns:(Noun:string, Kind:string, Embedding:dynamic), userIds:dynamic, currentTurnId:string, eveWeight:real) {{\n{Body}\n}}";

    // The turns whose words RankTurns packs, the same users and the same turn left out as query_transcript scores.
    // extend names a column read from the row before the turns are made one each, such as the person's name from its Payload.
    public static string SaidKql(string columns, string extend = "") => string.Join("\n", new[]
    {
        "Transcripts",
        "| where Role == \"Exchange\"",
        // The UserId column is tested first, so its index skips every other user's turns; reading the user from Payload for every row of every
        // user, as this did, made fnPack's time grow with all the trial copies in Transcripts rather than with this user's history.
        // An empty list is nobody, never everyone: eve-documentation/DECISIONS.md#decision-the-function-app-names-whose-memory-from-the-callers-token
        "| where UserId in (userIds) or (isempty(UserId) and set_has_element(userIds, tostring(Payload.UserId)))",
        "| where TranscriptId != currentTurnId",
        extend.Length > 0 ? "| extend " + extend : null,
        $"| summarize arg_max(Timestamp, {columns}) by TurnId = TranscriptId",
    }.OfType<string>());

    public static string Body => string.Join("\n",
        "let Vectors = nouns | where isnotempty(Noun) and array_length(Embedding) > 0 | extend Join = 1;",
        "let Turns = materialize(" + SaidKql("PromptEmbedding, ResponseEmbedding, PromptSummaryEmbedding, ResponseSummaryEmbedding, Answered"),
        // A turn Eve could not answer holds no fact, however close its words; a row from before the column is kept.
        "| where isnull(Answered) or Answered == true);",
        "let Sentences = Turns",
        "| where array_length(PromptEmbedding) > 0 or array_length(ResponseEmbedding) > 0 or array_length(PromptSummaryEmbedding) > 0 or array_length(ResponseSummaryEmbedding) > 0",
        "| extend Join = 1",
        "| join kind=inner hint.strategy=broadcast Vectors on Join",
        "| extend PromptSimilarity = iff(array_length(PromptEmbedding) > 0, series_cosine_similarity(PromptEmbedding, Embedding), real(null)),",
        "    ResponseSimilarity = iff(array_length(ResponseEmbedding) > 0, series_cosine_similarity(ResponseEmbedding, Embedding), real(null)),",
        "    PromptSummarySimilarity = iff(array_length(PromptSummaryEmbedding) > 0, series_cosine_similarity(PromptSummaryEmbedding, Embedding), real(null)),",
        "    ResponseSummarySimilarity = iff(array_length(ResponseSummaryEmbedding) > 0, series_cosine_similarity(ResponseSummaryEmbedding, Embedding), real(null))",
        // Each lane scored on its own, the Response's weighed, and the best names the lane, so a summary that fits better than the words says so.
        "| extend PromptLane = coalesce(PromptSimilarity, -1.0), PromptSummaryLane = coalesce(PromptSummarySimilarity, -1.0),",
        "    ResponseLane = iff(isnull(ResponseSimilarity), -1.0, ResponseSimilarity * eveWeight), ResponseSummaryLane = iff(isnull(ResponseSummarySimilarity), -1.0, ResponseSummarySimilarity * eveWeight)",
        "| extend Similarity = max_of(PromptLane, PromptSummaryLane, ResponseLane, ResponseSummaryLane)",
        $"| extend Lane = case(Similarity == PromptLane, \"{TranscriptLanes.Prompt}\", Similarity == PromptSummaryLane, \"{TranscriptLanes.PromptSummary}\", Similarity == ResponseLane, \"{TranscriptLanes.Response}\", \"{TranscriptLanes.ResponseSummary}\")",
        $"| project TurnId, Match = strcat(Kind, \">{SentenceMatch}\"), Noun, Matched = \"\", Lane, Similarity, PromptSimilarity, ResponseSimilarity;",
        $"let TurnEntities = materialize({EveTables.TranscriptEntities} | where TranscriptId in ((Turns | project TurnId)) | distinct TranscriptId, Author, Entity, Kind);",
        // Each distinct text is scored once against each prompt term of its kind, then given back to every turn that said it; the join on Kind
        // is the rule that a noun never meets a place.
        "let Scored = TurnEntities | distinct Entity, Kind",
        // Only the texts these turns said are read from EntityVectors, before the latest of each is kept, rather than the latest of every text.
        $"| join kind=inner ({EveTables.EntityVectors} | where Entity in ((TurnEntities | distinct Entity)) | summarize arg_max(Created, Embedding) by Entity) on Entity",
        "| join kind=inner hint.strategy=broadcast (Vectors | project Noun, Kind, PromptVector = Embedding) on Kind",
        "| project Entity, Kind, Noun, Raw = series_cosine_similarity(Embedding, PromptVector);",
        "let Entities = TurnEntities",
        "| join kind=inner Scored on Entity, Kind",
        $"| extend Answered = Author in (\"{TranscriptLanes.EveAuthor}\", \"{TranscriptLanes.EveSummaryAuthor}\")",
        "| extend Similarity = iff(Answered, Raw * eveWeight, Raw)",
        $"| project TurnId = TranscriptId, Match = strcat(Kind, \">\", Kind), Noun, Matched = Entity, Lane = {TranscriptLanes.LaneKql("Author")}, Similarity,",
        "    PromptSimilarity = iff(Answered, real(null), Raw), ResponseSimilarity = iff(Answered, Raw, real(null));",
        "union Sentences, Entities",
        "| summarize arg_max(Similarity, Matched, Lane, PromptSimilarity, ResponseSimilarity) by TurnId, Match, Noun",
        "| project TurnId, Match, Noun, Matched, Lane, Similarity = round(Similarity, 4), PromptSimilarity = round(PromptSimilarity, 4), ResponseSimilarity = round(ResponseSimilarity, 4)",
        "| order by Similarity desc, TurnId asc");
}
