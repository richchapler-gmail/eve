using System.Globalization;

namespace maas.Data;

// Sleep's first step: a person's Bronze chunks written since the last fold, a few at a time, folded into their Silver. One near-identical to a
// Silver chunk of the same person and kind adds its count and turn there; one near-identical to another of their chunks, new or old, makes a
// Silver chunk of them both; a chunk said once stays Bronze alone. eve-documentation/DECISIONS.md#decision-silver-chunks-fold-hourly-a-few-at-a-time-in-the-data-factory
public static class ChunkFolding
{
    public const string FunctionName = "fold_chunks";

    // Paused again: comparing 50 new chunks with a person's whole history ran Data Explorer out of memory on its first run, 1.2026.1219.227.
    public static readonly bool Paused = true;

    public const double SameBar = 0.95;

    // A person's Bronze chunks a run reads at most, oldest first; a trial user's are passed over unread, so a benchmark's batch of thousands is
    // never compared. Each is compared with that person's older chunks on the short vector, so a run's memory grows with this times their history.
    public const int MostReadPerRun = 50;

    // A Silver chunk stands for two or more Bronze chunks; one that stood for a single chunk only copied it.
    public const int FewestFolded = 2;

    // The embedding model's leading dimensions stand for the whole vector, so near-identical is judged on these; see DECISIONS.
    public const int LinkDimensions = 256;

    // What the Data Factory's hourly run sends: Silver replaced by Silver with this run's Bronze folded in.
    public static string Command => $".set-or-replace {EveTables.SilverChunks} <| {FunctionName}()";

    public static string FunctionCommand
        => $".create-or-alter function with (folder = \"chunks\", docstring = \"Private: SilverChunks with up to {MostReadPerRun} of a person's Bronze chunks written since the newest Folded folded in, trial users' passed over: a chunk the same words as, or a cosine at or above {Number(SameBar)} to, a Silver chunk of its person and kind adds to its Count, LastSaid and TranscriptIds; one near another of its person's chunks, new or old, makes a Silver chunk of them; a chunk said once stays Bronze. A row with no person carries Folded, where the next run starts.\", skipvalidation = true) {FunctionName}() {{\n{Body}\n}}";

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Words(string column)
        => $"trim(@'\\s+', replace_regex(tolower({column}), @'\\s+', ' '))";

    private static string Short(string column)
        => $"array_slice({column}, 0, {(LinkDimensions - 1).ToString(CultureInfo.InvariantCulture)})";

    private static string Near(string vector, string other)
        => $"series_cosine_similarity({vector}, {other}) >= {Number(SameBar)}";

    private static readonly string Person = $"isnotempty(UserId) and not(UserId startswith {KustoText.Quote(TrialRequests.TrialIdPrefix)})";

    private const string Keyed = "| extend Key = strcat(TranscriptId, '|', Author, '|', tostring(Position))";

    public static string Body => string.Join("\n",
        $"let Since = coalesce(toscalar({EveTables.SilverChunks} | summarize max(Folded)), datetime(1900-01-01));",
        // How far this run reads is found on ingestion times and people alone, before any vector is carried.
        $"let ReadUpTo = coalesce(toscalar({EveTables.Chunks} | where {Person} | extend Written = ingestion_time() | where Written > Since | project Written | top {MostReadPerRun} by Written asc | summarize max(Written)), Since);",
        $"let New = materialize({EveTables.Chunks}",
        $"| where {Person} and isnotempty(Chunk) and array_length(Embedding) > 0",
        "| extend Written = ingestion_time()",
        "| where Written > Since and Written <= ReadUpTo",
        $"| extend Vector = {Short("Embedding")}",
        "| summarize arg_max(Written, Chunk, Kind, Created, UserId, Vector) by TranscriptId, Author, Position",
        Keyed,
        $"| project UserId, Kind, Key, TranscriptId, Created, Written, Words = {Words("Chunk")}, Vector);",
        // Older chunks carry the short vector only, since a person's whole history of full vectors would not fit a run's memory.
        $"let Old = materialize({EveTables.Chunks}",
        "| where UserId in ((New | distinct UserId)) and isnotempty(Chunk) and array_length(Embedding) > 0",
        "| extend Written = ingestion_time()",
        "| where Written <= Since",
        $"| extend Vector = {Short("Embedding")}",
        "| summarize arg_max(Written, Chunk, Kind, Created, Vector) by TranscriptId, Author, Position, UserId",
        "| where Kind in ((New | distinct Kind))",
        Keyed,
        $"| project UserId, Kind, Key, TranscriptId, Created, Words = {Words("Chunk")}, Vector);",
        $"let Silver = materialize({EveTables.SilverChunks}",
        $"| where Count >= {FewestFolded}",
        "| serialize SilverRow = row_number()",
        $"| extend Words = {Words("Chunk")}, Vector = {Short("Embedding")});",
        "let SilverShort = Silver | project UserId, Kind, SilverRow, SilverWords = Words, SilverVector = Vector;",
        // A new chunk that matches a Silver chunk of its person and kind joins the earliest such.
        "let Matched = New",
        "| join kind=inner SilverShort on UserId, Kind",
        $"| where Words == SilverWords or {Near("Vector", "SilverVector")}",
        "| summarize SilverRow = min(SilverRow) by Key;",
        "let Missed = New | join kind=leftanti Matched on Key | project UserId, Kind, Key, TranscriptId, Created, Words, Vector;",
        // An old chunk a Silver chunk already stands for is not counted again.
        "let OldTaken = Old",
        "| join kind=inner SilverShort on UserId, Kind",
        $"| where Words == SilverWords or {Near("Vector", "SilverVector")}",
        "| distinct Key;",
        "let Pool = union Missed, (Old | join kind=leftanti OldTaken on Key);",
        // Every chunk near a missed new chunk, itself among them, joins the group of the earliest said; a chunk near two groups joins one of them.
        "let Links = Missed",
        "| join kind=inner (Pool | project UserId, Kind, Member = Key, MemberWords = Words, MemberVector = Vector, MemberCreated = Created) on UserId, Kind",
        $"| where Words == MemberWords or {Near("Vector", "MemberVector")}",
        "| project Key, Member, MemberCreated;",
        "let Leaders = Links | summarize arg_min(MemberCreated, Member) by Key | project Key, Leader = Member;",
        "let Groups = Links",
        "| join kind=inner Leaders on Key",
        "| summarize Leader = take_any(Leader) by Member",
        "| join kind=inner (Pool | project Member = Key, UserId, Kind, TranscriptId, Created) on Member",
        "| summarize arg_max(Created, Member), Count = count(), FirstSaid = min(Created), TranscriptIds = make_set(TranscriptId) by UserId, Kind, Leader",
        $"| where Count >= {FewestFolded};",
        // Each new Silver chunk speaks in its group's newest words, whose full vector is read for those few rows alone.
        $"let Newest = {EveTables.Chunks}",
        "| where UserId in ((Groups | distinct UserId))",
        Keyed,
        "| where Key in ((Groups | distinct Member))",
        "| extend Written = ingestion_time()",
        "| summarize arg_max(Written, Chunk, Embedding) by Key",
        "| project Member = Key, Chunk, Embedding;",
        "let Made = Groups",
        "| join kind=inner Newest on Member",
        "| project UserId, Chunk, Kind, Embedding, Count, FirstSaid, LastSaid = Created, TranscriptIds, Folded = ReadUpTo;",
        "let Absorbed = New | join kind=inner Matched on Key",
        $"| join kind=inner ({EveTables.Chunks} | where UserId in ((New | distinct UserId)) {Keyed} | where Key in ((Matched | distinct Key)) | extend Written = ingestion_time() | summarize arg_max(Written, Chunk, Embedding) by Key) on Key",
        "| summarize arg_max(Created, Chunk, Embedding), NewCount = count(), NewIds = make_set(TranscriptId) by SilverRow",
        "| project SilverRow, NewChunk = Chunk, NewEmbedding = Embedding, NewLast = Created, NewCount, NewIds;",
        "let Kept = Silver",
        "| join kind=leftouter Absorbed on SilverRow",
        "| extend Fresh = isnotnull(NewCount), Newer = isnotnull(NewCount) and NewLast > LastSaid",
        "| project UserId, Chunk = iff(Newer, NewChunk, Chunk), Kind, Embedding = iff(Newer, NewEmbedding, Embedding), Count = Count + coalesce(NewCount, tolong(0)),",
        "    FirstSaid, LastSaid = iff(Newer, NewLast, LastSaid), TranscriptIds = iff(Fresh, set_union(TranscriptIds, NewIds), TranscriptIds), Folded = iff(Fresh, ReadUpTo, Folded);",
        // The row with no person holds where this run read to, so the next run starts after it even when this one folded nothing.
        "let Mark = print UserId = '', Chunk = '', Kind = '', Embedding = dynamic([]), Count = tolong(0), FirstSaid = datetime(null), LastSaid = datetime(null), TranscriptIds = dynamic([]), Folded = ReadUpTo;",
        "union Kept, Made, Mark",
        "| project UserId, Chunk, Kind, Embedding, Count = tolong(Count), FirstSaid, LastSaid, TranscriptIds, Folded");
}
