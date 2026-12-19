using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace maas.Data;

// Silver as concepts: Haiku is handed a person's Bronze chunks that name one noun and proposes what two or more of them say in common; each concept
// is appended to SilverChunks through the Event Hub, and a noun's newest proposal is its current Silver.
// eve-documentation/DECISIONS.md#decision-silver-chunks-are-concepts-a-model-proposes-by-noun
public static class ConceptFolding
{
    public const string FunctionName = "propose_concepts";
    public const string Caller = "propose-concepts";
    public const string Model = TurnSummary.RestateModel;
    public const int MostChunksPerCall = 200;
    public const int MaxTokens = 4000;
    public const string NounField = "noun";

    public const string Instruction =
        "You are given numbered statements from one person's past conversations, each naming the same noun. Find what two or more of them say in common. "
        + "Merge statements that say the same thing in different words into one concept, written as one plain sentence that keeps every detail they agree on. "
        + "Never merge statements that say different things. A statement belongs to at most one concept. Leave out anything only one statement says. "
        + "Reply with JSON alone, no other words: {\"concepts\":[{\"concept\":\"...\",\"kind\":\"fact|opinion|plan\",\"statements\":[1,2]}]}";

    // A person's noun that the most of their turns name and that has no concept yet, so the asked-for run picks it when no noun is given.
    public static string PickQuery(string userId)
        => string.Join("\n",
            $"let Proposed = {EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Noun) | distinct Noun;",
            $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) | distinct TranscriptId",
            $"| join kind=inner ({EveTables.TranscriptEntities} | where Kind in ('{TranscriptEntities.NounKind}', '{TranscriptEntities.LocationKind}') | project TranscriptId, Noun = tolower(Entity)) on TranscriptId",
            "| summarize Turns = dcount(TranscriptId) by Noun",
            "| where Noun !in (Proposed)",
            "| top 1 by Turns desc",
            "| project Noun");

    // The person's newest chunks naming the noun, each as recall reads it, its latest write.
    public static string ChunksQuery(string userId, string noun)
        => string.Join("\n",
            $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) | extend Written = ingestion_time()",
            "| summarize arg_max(Written, Chunk, Kind, Created) by TranscriptId, Author, Position",
            $"| where Chunk has {KustoText.Quote(noun.Trim())}",
            $"| top {MostChunksPerCall.ToString(CultureInfo.InvariantCulture)} by Created desc",
            "| order by Created asc",
            "| project TranscriptId, Author, Position, Kind, Chunk, Created");

    // A noun's current concepts are its newest proposal; older rows stay as its history.
    public static string CurrentQuery
        => string.Join("\n",
            $"{EveTables.SilverChunks} | where isnotempty(Noun)",
            $"| join kind=inner ({EveTables.SilverChunks} | where isnotempty(Noun) | summarize Folded = max(Folded) by UserId, Noun) on UserId, Noun, Folded",
            $"| where Count >= {ChunkFolding.FewestFolded}");

    public sealed record Statement(string TranscriptId, string Author, int Position, string Kind, string Chunk, DateTime Created)
    {
        public string Key => $"{TranscriptId}|{Author}|{Position.ToString(CultureInfo.InvariantCulture)}";
    }

    public sealed record Proposal(string Concept, string Kind, IReadOnlyList<int> Statements);

    public static string Prompt(string noun, IReadOnlyList<Statement> statements)
    {
        var text = new StringBuilder($"Noun: {noun.Trim()}\n");
        for (int index = 0; index < statements.Count; index++)
            text.Append(CultureInfo.InvariantCulture, $"{index + 1}. [{statements[index].Kind}] {statements[index].Chunk.Trim()}\n");
        return text.ToString();
    }

    // The model's JSON, read from its first brace to its last so a stray word around it does not lose the answer.
    public static IReadOnlyList<Proposal> Parse(string response)
    {
        int start = response.IndexOf('{');
        int end = response.LastIndexOf('}');
        if (start < 0 || end <= start)
            return [];
        JsonNode? root;
        try { root = JsonNode.Parse(response[start..(end + 1)]); }
        catch (System.Text.Json.JsonException) { return []; }
        if (root?["concepts"] is not JsonArray concepts)
            return [];
        var proposals = new List<Proposal>();
        foreach (var item in concepts.OfType<JsonObject>())
        {
            string concept = Text(item["concept"]);
            string kind = Text(item["kind"]);
            var numbers = (item["statements"] as JsonArray ?? new JsonArray()).Select(number => number is JsonValue value && value.TryGetValue(out int n) ? n : 0).Where(n => n > 0).Distinct().ToList();
            if (concept.Length > 0)
                proposals.Add(new Proposal(concept, kind, numbers));
        }
        return proposals;
    }

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty;

    public sealed record ConceptRow(string UserId, string Chunk, string Kind, double[] Embedding, long Count, DateTime FirstSaid, DateTime LastSaid,
        IReadOnlyList<string> TranscriptIds, DateTime Folded, string Noun, IReadOnlyList<string> ChunkKeys, string Model);

    // Each proposal two or more real statements stand behind, a statement taken by the first concept that names it; one row a concept.
    public static IReadOnlyList<ConceptRow> Rows(string userId, string noun, IReadOnlyList<Statement> statements, IReadOnlyList<Proposal> proposals, DateTime folded)
    {
        var taken = new HashSet<int>();
        var rows = new List<ConceptRow>();
        foreach (var proposal in proposals)
        {
            var behind = proposal.Statements.Where(number => number <= statements.Count && taken.Add(number)).Select(number => statements[number - 1]).ToList();
            if (behind.Count < ChunkFolding.FewestFolded)
                continue;
            string kind = proposal.Kind.Length > 0 ? proposal.Kind : behind[^1].Kind;
            rows.Add(new ConceptRow(userId, proposal.Concept, kind, [], behind.Count, behind.Min(statement => statement.Created), behind.Max(statement => statement.Created),
                behind.Select(statement => statement.TranscriptId).Distinct(StringComparer.Ordinal).ToList(), folded, noun.Trim().ToLowerInvariant(),
                behind.Select(statement => statement.Key).ToList(), Model));
        }
        return rows;
    }
}
