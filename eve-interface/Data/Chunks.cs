using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One Chunks row as embed_turn sends it to the records hub: one chunk of one speaker's summary, what kind of chunk it is, its place in that summary
// and its own vector, so recall can match one chunk rather than a turn's whole summary. decision-a-summary-is-kept-a-chunk-a-row-in-one-table
// Author is TranscriptLanes' UserSummary or EveSummary, as TranscriptEntities names a summary's speaker.
public sealed record ChunkRecord(
    string TranscriptId, string UserId, string Author, int Position, string Chunk, IReadOnlyList<double> Embedding, System.DateTimeOffset Created, string Kind)
{
    // Which writing of its turn this is, the same on every row of one writing however far apart they land; a later writing's is higher.
    public long Write { get; init; }
}

// One chunk as Transcripts shows it: its place, its words, its kind, its vector's first numbers and its tier, Bronze unless Re-Chunk or Distill made it.
public sealed record ChunkShown(int Position, string Chunk, string VectorStart, string Kind = ChunkKinds.Statement)
{
    public string Tier { get; init; } = ChunkTiers.Bronze;

    public string Tip => VectorStart.Length > 0 ? $"{Kind}: {VectorStart}" : $"{Tier} {Kind}";
}

// One line of a summary as the summarizer marks it: what kind of chunk it is and what it says.
public sealed record ChunkLine(string Kind, string Text);

// What a chunk is: something so, something thought, something liked or wanted, something meant to be done, something asked, or something said to be funny.
public static class ChunkKinds
{
    public const string Fact = "fact";
    public const string Opinion = "opinion";
    public const string Preference = "preference";
    public const string Plan = "plan";
    // A question asked is neither so nor thought, and filed as an opinion it would answer a later question as if it were one.
    public const string Question = "question";
    // Not meant word for word, such as a joke, sarcasm or a saying: kept and shown in Bronze, and read by nothing that remembers. decision-a-joke-is-kept-and-never-remembered
    public const string Figurative = "figurative";
    // What a joke alone was filed as before the kind took in every figure of speech; a row that says so reads as figurative.
    public const string Joke = "joke";
    // The whole turn restated in one plain line, so a question asked again reads, and matches, as it did before.
    public const string Summary = "summary";

    public static readonly IReadOnlyList<string> All = [Fact, Opinion, Preference, Plan, Question, Figurative, Joke, Summary];

    // What a chunk kept as a fact reads as wherever it is shown, since it was only said and nobody checked it. Rows keep the word the chunking prompts write.
    public const string Statement = "statement";

    // A kept kind as a screen, a tool or the Packed Prompt names it; one never kept is a statement too.
    public static string Shown(string? kind) => kind is null or "" or Fact ? Statement : kind == Joke ? Figurative : kind;

    // A shown kind as a row keeps it, for one handed back.
    public static string Kept(string kind) => kind == Statement ? Fact : kind == Joke ? Figurative : kind;

    // Both words a row may hold for what was not meant word for word.
    public static readonly IReadOnlyList<string> NotMeant = [Figurative, Joke];

    // The kinds that answer nothing, so none of them comes back as a memory.
    public static readonly IReadOnlyList<string> NeverRecalled = [Question, .. NotMeant];

    // The KQL that leaves out what was not meant, and keeps a question.
    public static string Meant(string column) => LeavesOut(column, NotMeant);

    // The KQL that leaves those kinds out.
    public static string Recalled(string column) => LeavesOut(column, NeverRecalled);

    public static string LeavesOut(string column, IEnumerable<string> kinds) => $"{column} !in ({string.Join(", ", kinds.Select(KustoText.Quote))})";
}

public static class Chunks
{
    // A turn summarized again keeps only its last writing's chunks, the rows of its highest Write. One kept before rows had a Write goes by when it landed: a row
    // more than LatestWriteWindow before the turn's last is an earlier writing's, and rows with no landing time are all kept. decision-a-turns-chunks-carry-the-number-of-their-writing
    public const string LatestWriteWindow = "10m";

    // The number a writing that begins now takes.
    public static long WriteAt(System.DateTimeOffset begun) => begun.ToUnixTimeMilliseconds();

    // The rows of a Chunks expression that holds UserId and Write and extends Written = ingestion_time(), narrowed to each turn's last writing by whose it is; the expression is written
    // twice rather than named, so it can stand inside a lookup's parentheses.
    public static string LatestWrite(string source)
        => $"{source} | join kind=inner ({source} | summarize LastWritten = max(Written), LastWrite = max(Write) by UserId, TranscriptId) on UserId, TranscriptId"
            + $" | where iff(coalesce(LastWrite, 0) > 0, Write == LastWrite, isnull(LastWritten) or Written >= LastWritten - {LatestWriteWindow})";

    // One side of one writing of a turn, each place once.
    public static string WritingQuery(string userId, string transcriptId, string author, long write)
        => $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and TranscriptId == {KustoText.Quote(transcriptId)} and Author == {KustoText.Quote(author)} and Write == {write.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            + " | summarize take_any(Chunk, Kind, Created) by Position | order by Position asc";

    // A page's list of one speaker's chunks as Data Explorer packs it, in their place order; anything unreadable reads as none.
    public static IReadOnlyList<ChunkShown> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return (System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonArray ?? [])
                .OfType<System.Text.Json.Nodes.JsonObject>()
                .Select(item => new ChunkShown(
                    item["Position"] is System.Text.Json.Nodes.JsonValue position && position.TryGetValue(out int place) ? place : 0,
                    item["Chunk"]?.ToString() ?? string.Empty,
                    item["VectorStart"]?.ToString() ?? string.Empty,
                    ChunkKinds.Shown(item["Kind"]?.ToString()))
                { Tier = item["Tier"]?.ToString() is { Length: > 0 } tier ? tier : ChunkTiers.Bronze })
                .Where(chunk => chunk.Chunk.Length > 0)
                .OrderBy(chunk => chunk.Position)
                .ToArray();
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    // The chunking model's own thinking written out as if it were a chunk, "Wait, I need to follow rules": by how it opens, by saying who the speaker is, or by taking
    // back its NONE. Never by words like the speaker or chunk alone, which true memories hold too. decision-a-model-talking-to-itself-is-no-memory
    public const string SelfTalk = "^(Wait|Hmm)(,|\\s*[\u2014\u2013]|\\s+-)|^Speaking:|^The speaker is [\"\u201C]the answer|\\bNONE\\.?\\s+(Wait|Hmm)\\b";

    public static bool IsSelfTalk(string text) => System.Text.RegularExpressions.Regex.IsMatch(text, SelfTalk);

    // The same rule in KQL, for the rows kept before it.
    public static string TalksToItself(string column) => $"({column} has_any ('Wait', 'Hmm', 'Speaking', 'speaker') and {column} matches regex {KustoText.Quote(SelfTalk)})";

    // A summary's chunks, one to a line as the model writes them, each marked with its kind, "opinion: the owner thinks…"; a list marker is taken
    // off, a heading line such as "Salient facts:" left out since it introduces the chunks rather than being one, and an unmarked line read as a
    // fact. A line that says again what one before it said is one saying and kept once, and the model's talk to itself is none.
    public static IReadOnlyList<ChunkLine> Lines(string? summary)
        => (summary ?? string.Empty).Split('\n')
            .Select(line => line.Trim().TrimStart('-', '*', '•').Trim())
            .Where(line => line.Length > 0 && !line.EndsWith(':'))
            .Select(Marked)
            .Where(line => line.Text.Length > 0 && !IsSelfTalk(line.Text))
            .DistinctBy(line => ChunkRechunking.Said(line.Text))
            .ToArray();

    // A chunk of an answer as it is kept, which says whose claim it is, "Eve says the ship sails at noon", and the claim alone, which its vector is made
    // from, since an opening every one of her chunks shares only draws them together. decision-eves-side-is-said-by-eve
    public static (string Kept, string Claim) SaidByEve(string text)
    {
        const System.Text.RegularExpressions.RegexOptions Plain = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        string claim = System.Text.RegularExpressions.Regex.Replace(text, @"^(the answer|eve) (says|said)( that)?,?\s+", string.Empty, Plain);
        // What she did other than say it is hers already.
        string did = System.Text.RegularExpressions.Regex.Replace(claim, @"^the answer(?= (asks|asked|thinks|suggests|recommends|plans|offers|wants|agrees)\b)", "Eve", Plain);
        if (System.Text.RegularExpressions.Regex.IsMatch(did, @"^eve\b(?!['\u2019])", Plain))
            return ("Eve" + did[3..], "Eve" + did[3..]);
        string joined = System.Text.RegularExpressions.Regex.Replace(claim, @"^(The|A|An|This|That|These|Those|It|There|No|Each|Every|All|Some)(?= )", first => first.Value.ToLowerInvariant());
        return ("Eve says " + joined, claim);
    }

    // The chunks' words alone, as a one-line summary shows them.
    public static IReadOnlyList<string> Of(string? summary) => Lines(summary).Select(line => line.Text).ToArray();

    private static ChunkLine Marked(string line)
    {
        int colon = line.IndexOf(':');
        if (colon > 0 && ChunkKinds.All.FirstOrDefault(kind => string.Equals(kind, line[..colon].Trim(), System.StringComparison.OrdinalIgnoreCase)) is { } kind)
            return new ChunkLine(ChunkKinds.Kept(kind), line[(colon + 1)..].Trim());
        return new ChunkLine(ChunkKinds.Fact, line);
    }
}
